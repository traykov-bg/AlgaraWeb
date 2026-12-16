using System.ComponentModel.DataAnnotations;

namespace Algara.Data.Models;

public class HeroSlide
{
    public int N { get; set; }

    [MaxLength(2048)]
    public string ImageUrl { get; set; } = string.Empty;

    [MaxLength(200)]
    public string? EyebrowText { get; set; }

    [MaxLength(300)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(500)]
    public string? Subtitle { get; set; }

    [MaxLength(100)]
    public string ButtonText { get; set; } = "Разгледай каталога";

    [MaxLength(2048)]
    public string ButtonUrl { get; set; } = "/Product";

    public int DisplayOrder { get; set; } = 0;

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    // The full order includes hidden slides. Legacy positions may be tied, so swapping
    // DisplayOrder alone would leave the N tie-breaker in charge of the order.
    public static bool TryMove(List<HeroSlide> ordered, int n, int direction, int neighborN)
    {
        if (direction is not (-1 or 1)) return false;
        var index = ordered.FindIndex(s => s.N == n);
        var target = index + direction;
        if (index < 0 || target < 0 || target >= ordered.Count || ordered[target].N != neighborN)
            return false;

        (ordered[index], ordered[target]) = (ordered[target], ordered[index]);
        for (var i = 0; i < ordered.Count; i++) ordered[i].DisplayOrder = i + 1;
        return true;
    }
}
