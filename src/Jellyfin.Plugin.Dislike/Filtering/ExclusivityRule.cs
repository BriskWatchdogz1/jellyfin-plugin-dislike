using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.Dislike.Filtering;

/// <summary>
/// What a user data request means for the exclusion of favourite and dislike (pure rule, decision D12).
/// </summary>
public enum ExclusivityKind
{
    /// <summary>The request touches neither mark.</summary>
    None,

    /// <summary>The request sets a favourite: the dislike must go.</summary>
    ClearRating,

    /// <summary>The request sets a dislike: the favourite must go.</summary>
    ClearFavorite
}

/// <summary>
/// Result of <see cref="ExclusivityRule.Decide"/>.
/// </summary>
/// <param name="Kind">What to clear.</param>
/// <param name="ItemId">The item of the request.</param>
/// <param name="UserId">The user named in the request, if any.</param>
public sealed record ExclusivityDecision(ExclusivityKind Kind, Guid ItemId, Guid? UserId);

/// <summary>
/// Maps the stock actions that set a favourite or a dislike to the mark that has to be removed.
/// </summary>
public static class ExclusivityRule
{
    /// <summary>
    /// Decides from the action name and its arguments (new and legacy routes, and the user data body).
    /// </summary>
    /// <param name="actionName">Action name.</param>
    /// <param name="args">Action arguments.</param>
    /// <returns>The decision; <see cref="ExclusivityKind.None"/> when nothing has to be cleared.</returns>
    public static ExclusivityDecision Decide(string actionName, IDictionary<string, object?> args)
    {
        ArgumentNullException.ThrowIfNull(actionName);
        ArgumentNullException.ThrowIfNull(args);

        var none = new ExclusivityDecision(ExclusivityKind.None, Guid.Empty, null);
        if (!args.TryGetValue("itemId", out var rawItem) || rawItem is not Guid itemId || itemId == Guid.Empty)
        {
            return none;
        }

        Guid? userId = args.TryGetValue("userId", out var rawUser) && rawUser is Guid user && user != Guid.Empty ? user : null;
        switch (actionName)
        {
            case "MarkFavoriteItem":
            case "MarkFavoriteItemLegacy":
                return new ExclusivityDecision(ExclusivityKind.ClearRating, itemId, userId);
            case "UpdateUserItemRating":
            case "UpdateUserItemRatingLegacy":
                return args.TryGetValue("likes", out var likes) && likes is bool liked && !liked
                    ? new ExclusivityDecision(ExclusivityKind.ClearFavorite, itemId, userId)
                    : none;
            case "UpdateItemUserData":
            case "UpdateItemUserDataLegacy":
                return FromBody(args, itemId, userId, none);
            default:
                return none;
        }
    }

    private static ExclusivityDecision FromBody(IDictionary<string, object?> args, Guid itemId, Guid? userId, ExclusivityDecision none)
    {
        var body = args.TryGetValue("userDataDto", out var dto) ? dto : null;
        if (body is null)
        {
            return none;
        }

        var type = body.GetType();
        var favourite = type.GetProperty("IsFavorite")?.GetValue(body) as bool?;
        var likes = type.GetProperty("Likes")?.GetValue(body) as bool?;
        if (favourite == true && likes != false)
        {
            return new ExclusivityDecision(ExclusivityKind.ClearRating, itemId, userId);
        }

        if (likes == false && favourite != true)
        {
            return new ExclusivityDecision(ExclusivityKind.ClearFavorite, itemId, userId);
        }

        return none;
    }
}
