using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Selectable desktop UI layout modes supporting all three redesign directions:
/// A (Cinema Vault), B (Archival Deck), and C (Three-Pane Studio).
/// </summary>
public enum UiLayoutMode
{
    /// <summary>Direction A: unified left navigation rail, global command search bar, featured hero banner, 4-column vault cards, and collapsible right inspector.</summary>
    CinemaVault,

    /// <summary>Direction B: sharp architectural studio chrome, attached top tabs, dense 4-column grid, compact queue table, and docked bottom quick-action bar.</summary>
    ArchivalDeck,

    /// <summary>Direction C: slim top bar with bold active tab pill, contextual left sidebar, spacious 3-column cards, and right inspector drawer.</summary>
    Studio
}

/// <summary>
/// Metadata for a selectable UI layout preset.
/// </summary>
public record UiLayoutInfo(
    string Id,
    UiLayoutMode Mode,
    string DisplayName,
    string ShortLabel,
    string Description) : ShownRecord
{
    public static IReadOnlyList<UiLayoutInfo> All { get; } =
    [
        new UiLayoutInfo(
            "CinemaVault",
            UiLayoutMode.CinemaVault,
            Loc.T("Layout.CinemaVault"),
            Loc.T("Layout.CinemaVaultShort"),
            Loc.T("Layout.CinemaVaultDescription")),
        new UiLayoutInfo(
            "ArchivalDeck",
            UiLayoutMode.ArchivalDeck,
            Loc.T("Layout.ArchivalDeck"),
            Loc.T("Layout.ArchivalDeckShort"),
            Loc.T("Layout.ArchivalDeckDescription")),
        new UiLayoutInfo(
            "Studio",
            UiLayoutMode.Studio,
            Loc.T("Layout.Studio"),
            Loc.T("Layout.StudioShort"),
            Loc.T("Layout.StudioDescription"))
    ];

    public static UiLayoutMode Parse(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return UiLayoutMode.CinemaVault;

        return All.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase))?.Mode
               ?? UiLayoutMode.CinemaVault;
    }

    public static UiLayoutInfo FromId(string? id) =>
        All.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? All[0];
}
