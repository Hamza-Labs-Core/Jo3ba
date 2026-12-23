using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data.Repositories;

public partial class VideoRepository
{
    public async Task<bool> IsFileNameOfAnotherVideoAsync(string folder, string name, int videoId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var like = AppPaths.FileNameLikePattern(name + ".") + "%";
        var files = await context.Videos.AsNoTracking()
            .Where(v => v.Id != videoId && v.FilePath != null && EF.Functions.Like(v.FilePath, like, AppPaths.LikeEscape))
            .Select(v => v.FilePath!)
            .ToListAsync();
        return files.Any(file => ChosenFileName.IsMediaExtension(Path.GetExtension(file)) &&
                                 AppPaths.SameStoredPath(file, Path.Combine(folder, name + Path.GetExtension(file))));
    }
}
