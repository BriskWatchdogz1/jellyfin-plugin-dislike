using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Dislike.Filtering;
using Jellyfin.Plugin.Dislike.Services;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Dto;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Dislike.Tests;

public class ExclusivityTests
{
    private static readonly string _assembly = typeof(ItemsController).Assembly.GetName().Name!;

    private sealed class FakeEditor : IUserDataEditor
    {
        public List<(string What, Guid User, Guid Item)> Calls { get; } = [];

        public bool Throws { get; set; }

        public Task<bool> ClearRatingAsync(Guid userId, Guid itemId, CancellationToken cancellationToken) => Record("rating", userId, itemId);

        public Task<bool> ClearFavoriteAsync(Guid userId, Guid itemId, CancellationToken cancellationToken) => Record("favorite", userId, itemId);

        private Task<bool> Record(string what, Guid user, Guid item)
        {
            if (Throws)
            {
                throw new InvalidOperationException("db down");
            }

            Calls.Add((what, user, item));
            return Task.FromResult(true);
        }
    }

    private sealed class FakeAuth : IAuthorizationContext
    {
        public Guid UserId { get; set; } = Guid.NewGuid();

        public bool IsApiKey { get; set; }

        public Task<AuthorizationInfo> GetAuthorizationInfo(HttpContext requestContext) => Task.FromResult(Info());

        public Task<AuthorizationInfo> GetAuthorizationInfo(HttpRequest requestContext) => Task.FromResult(Info());

        private AuthorizationInfo Info() => new()
        {
            User = new Jellyfin.Database.Implementations.Entities.User("tester", "auth", "reset") { Id = UserId },
            IsApiKey = IsApiKey
        };
    }

    private static Dictionary<string, object?> Args(Guid item, Guid? user = null, bool? likes = null, object? body = null)
    {
        var args = new Dictionary<string, object?> { ["itemId"] = item, ["userId"] = user };
        if (likes is not null)
        {
            args["likes"] = likes.Value;
        }

        if (body is not null)
        {
            args["userDataDto"] = body;
        }

        return args;
    }

    private static async Task<int> Run(ExclusivityFilter filter, string kind, string action, Dictionary<string, object?> args)
    {
        var type = kind == "other" ? typeof(OtherController) : typeof(ItemsController);
        var descriptor = new ControllerActionDescriptor { ControllerTypeInfo = type.GetTypeInfo(), ControllerName = "UserLibrary", ActionName = action };
        var ctx = new ActionExecutingContext(new ActionContext(new DefaultHttpContext(), new RouteData(), descriptor), new List<IFilterMetadata>(), args, new object());
        var calls = 0;
        await filter.OnActionExecutionAsync(ctx, () =>
        {
            calls++;
            return Task.FromResult(new ActionExecutedContext(ctx, new List<IFilterMetadata>(), new object()));
        });
        return calls;
    }

    private static (ExclusivityFilter Filter, FakeEditor Editor, FakeAuth Auth) Create(string? assembly = null)
    {
        var editor = new FakeEditor();
        var auth = new FakeAuth();
        return (new ExclusivityFilter(editor, auth, NullLogger<ExclusivityFilter>.Instance, assembly ?? _assembly), editor, auth);
    }

    [Theory]
    [InlineData("MarkFavoriteItem")]
    [InlineData("MarkFavoriteItemLegacy")]
    public async Task FavouriteRemovesTheDislike(string action)
    {
        var (filter, editor, auth) = Create();
        var item = Guid.NewGuid();
        Assert.Equal(1, await Run(filter, "api", action, Args(item, action.EndsWith("Legacy", StringComparison.Ordinal) ? auth.UserId : null)));
        Assert.Equal([("rating", auth.UserId, item)], editor.Calls);
    }

    [Theory]
    [InlineData("UpdateUserItemRating")]
    [InlineData("UpdateUserItemRatingLegacy")]
    public async Task DislikeRemovesTheFavourite(string action)
    {
        var (filter, editor, auth) = Create();
        var item = Guid.NewGuid();
        Assert.Equal(1, await Run(filter, "api", action, Args(item, null, likes: false)));
        Assert.Equal([("favorite", auth.UserId, item)], editor.Calls);
    }

    [Fact]
    public async Task ALikeOrAnUnrelatedActionChangesNothing()
    {
        var (filter, editor, _) = Create();
        var item = Guid.NewGuid();
        Assert.Equal(1, await Run(filter, "api", "UpdateUserItemRating", Args(item, null, likes: true)));
        Assert.Equal(1, await Run(filter, "api", "UnmarkFavoriteItem", Args(item)));
        Assert.Equal(1, await Run(filter, "api", "DeleteUserItemRating", Args(item)));
        Assert.Equal(1, await Run(filter, "api", "GetItem", Args(item)));
        Assert.Empty(editor.Calls);
    }

    [Fact]
    public async Task UserDataBodyDecidesByTheMarkItSets()
    {
        var (filter, editor, auth) = Create();
        var item = Guid.NewGuid();
        await Run(filter, "api", "UpdateItemUserData", Args(item, null, body: new UpdateUserItemDataDto { IsFavorite = true }));
        await Run(filter, "api", "UpdateItemUserDataLegacy", Args(item, null, body: new UpdateUserItemDataDto { Likes = false }));
        await Run(filter, "api", "UpdateItemUserData", Args(item, null, body: new UpdateUserItemDataDto { Played = true }));
        await Run(filter, "api", "UpdateItemUserData", Args(item, null, body: new UpdateUserItemDataDto { IsFavorite = true, Likes = false }));
        Assert.Equal([("rating", auth.UserId, item), ("favorite", auth.UserId, item)], editor.Calls);
    }

    [Fact]
    public async Task OnlyTheCallersOwnDataAndOnlyServerControllers()
    {
        var (filter, editor, auth) = Create();
        var item = Guid.NewGuid();
        Assert.Equal(1, await Run(filter, "api", "MarkFavoriteItemLegacy", Args(item, Guid.NewGuid())));
        var (foreign, foreignEditor, _) = Create("Some.Other.Assembly");
        Assert.Equal(1, await Run(foreign, "api", "MarkFavoriteItem", Args(item)));
        Assert.Empty(foreignEditor.Calls);
        auth.IsApiKey = true;
        Assert.Equal(1, await Run(filter, "api", "MarkFavoriteItem", Args(item)));
        Assert.Empty(editor.Calls);
    }

    [Fact]
    public async Task AnErrorStillRunsTheAction()
    {
        var (filter, editor, _) = Create();
        editor.Throws = true;
        Assert.Equal(1, await Run(filter, "api", "MarkFavoriteItem", Args(Guid.NewGuid())));
    }
}
