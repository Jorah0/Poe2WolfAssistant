using Poe2Assistant.Core.Ocr;

namespace Poe2Assistant.Core.Auras;

/// <summary>Where the screen auras look, as fractions of the game window.</summary>
public sealed record ScreenLayout(OcrRegion LifeGlobe, OcrRegion ManaGlobe, OcrRegion Flasks, OcrRegion BuffBar, OcrRegion TreeHeader)
{
    // ponytail: 4K guesses, unverified until the owner's screenshots
    public static readonly ScreenLayout Default4K = new(
        LifeGlobe: new(0.0, 0.80, 0.09, 0.20),
        ManaGlobe: new(0.91, 0.80, 0.09, 0.20),
        Flasks: new(0.10, 0.90, 0.12, 0.10),
        BuffBar: new(0.0, 0.0, 0.45, 0.08),
        TreeHeader: new(0.35, 0.0, 0.30, 0.06));
}
