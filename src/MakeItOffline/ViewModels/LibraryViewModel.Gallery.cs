using System.Collections.ObjectModel;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// The gallery: cards in rows that only exist on screen (LI3), and the card size chosen in Settings (LI27).
/// </summary>
public partial class LibraryViewModel
{
    /// <summary>The space after each card, across and down.</summary>
    public const double CardGap = 12;

    private GalleryRows? _galleryRows;
    private double _galleryWidth;

    /// <summary>The loaded videos cut into rows of cards, for the gallery's virtualising panel.</summary>
    public GalleryRowCollection GalleryRows => (_galleryRows ??= new GalleryRows(Videos)).Rows;

    /// <summary>How many cards a gallery row holds.</summary>
    public int GalleryColumns => _galleryRows?.Columns ?? 1;

    /// <summary>The gallery card size from Settings; Small, Jo3ba's usual cards, when there are no settings.</summary>
    public CardSize CardSize => CurrentSettings?.LibraryCardSize ?? CardSize.Small;

    private double CardScale => CardSizes.Scale(CardSize);

    /// <summary>Direction C (Studio) uses wider cards; Directions A and B use tighter ones. Both grow with the card size.</summary>
    public double CardWidth => (IsStudioLayout ? 286 : 234) * CardScale;

    /// <summary>The thumbnail's height on a card.</summary>
    public double CardThumbnailHeight => CardSizes.ThumbnailHeight * CardScale;

    /// <summary>The card: its thumbnail, then the title and details, which keep their height.</summary>
    public double CardHeight => (IsStudioLayout ? 242 : 216) - CardSizes.ThumbnailHeight + CardThumbnailHeight;

    /// <summary>The gallery is <paramref name="width"/> wide: as many cards as fit go in each row.</summary>
    public void SetGalleryWidth(double width)
    {
        _galleryWidth = width;
        UpdateGalleryColumns();
    }

    private void UpdateGalleryColumns()
    {
        var columns = ViewModels.GalleryRows.ColumnsFor(_galleryWidth, CardWidth, CardGap);
        _galleryRows ??= new GalleryRows(Videos);
        if (_galleryRows.Columns == columns)
            return;

        _galleryRows.Columns = columns;
        _logger.LogDebug("Gallery rows hold {Columns} cards (Width={Width}, CardWidth={CardWidth})", columns, _galleryWidth, CardWidth);
        OnPropertyChanged(nameof(GalleryColumns));
    }

    partial void OnVideosChanged(ObservableCollection<Video> value)
    {
        var columns = GalleryColumns;
        _galleryRows?.Dispose();
        _galleryRows = new GalleryRows(value) { Columns = columns };
        OnPropertyChanged(nameof(GalleryRows));
    }

    partial void OnUiLayoutChanged(UiLayoutMode value) => UpdateGalleryColumns();

    /// <summary>The card size changed in Settings: the cards and the rows follow at once.</summary>
    private void OnCardSizeChanged()
    {
        _logger.LogInformation("Gallery card size: {CardSize}", CardSize);
        OnPropertyChanged(nameof(CardSize));
        OnPropertyChanged(nameof(CardWidth));
        OnPropertyChanged(nameof(CardHeight));
        OnPropertyChanged(nameof(CardThumbnailHeight));
        UpdateGalleryColumns();
    }
}
