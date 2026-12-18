namespace MakeItOffline.Avalonia.Models;

/// <summary>How big the Library's gallery cards and their thumbnails are (Tartube's thumbnail size).</summary>
public enum CardSize
{
    Tiny,
    Small,
    Medium,
    Large,
    Enormous
}

/// <summary>The sizes of <see cref="CardSize"/>.</summary>
public static class CardSizes
{
    /// <summary>The thumbnail's height on a Small card, Jo3ba's usual card.</summary>
    public const double ThumbnailHeight = 126;

    /// <summary>How much bigger than a Small card each size is.</summary>
    public static double Scale(CardSize size) => size switch
    {
        CardSize.Tiny => 0.7,
        CardSize.Medium => 1.35,
        CardSize.Large => 1.75,
        CardSize.Enormous => 2.3,
        _ => 1.0
    };
}
