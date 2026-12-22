using System.Collections.Generic;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>Videos dropped on a library folder, and the question asked before they are moved.</summary>
public sealed record PendingVideoMove(IReadOnlyList<int> VideoIds, int FolderId, string FolderName, bool MovesFiles = false)
{
    public string Question => VideoIds.Count == 1
        ? Loc.F("LibraryOrganizeDialogs.MoveVideoTo", FolderName)
        : Loc.F("LibraryOrganizeDialogs.MoveVideosTo", VideoIds.Count, FolderName);

    public string Note => Loc.T(MovesFiles ? "LibraryOrganizeDialogs.MoveVideosFilesToo" : "LibraryOrganizeDialogs.MoveVideosFilesStay");
}
