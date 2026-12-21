namespace Poe2Assistant.Core.Ocr;

/// <summary>Screen region as fractions of the game window, so it works at any resolution.</summary>
public sealed record OcrRegion(double X, double Y, double W, double H)
{
    // ponytail: Character panel position guessed for 3840x2160 default UI scale; adjustable in settings.
    public static readonly OcrRegion Default4K = new(0.0, 0.07, 0.33, 0.86);

    public (int X, int Y, int W, int H) ToPixels(int winX, int winY, int winW, int winH) =>
        (winX + R(X * winW), winY + R(Y * winH), R(W * winW), R(H * winH));

    static int R(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);
}
