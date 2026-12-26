namespace Iris.Core.Overlay;

public static class OverlayTextWidth
{
    public static double Of(string text)
    {
        var width = 0;
        foreach (var letter in text)
            width += letter switch
            {
                >= FirstAscii and <= '~' => Ascii[letter - FirstAscii],
                >= FirstLatin and <= '\u00FF' => Latin[letter - FirstLatin],
                < '\u0590' => Alphabet,
                _ => Other,
            };
        return width / 1000.0;
    }

    private const char FirstAscii = ' ', FirstLatin = '\u00C0';

    private const int Alphabet = 650, Other = 1000;

    private static readonly short[] Ascii =
    [
        260, 350, 430, 756, 645, 991, 655, 250, 363, 363, 630, 600, 350, 438, 350, 386,
        665, 570, 630, 651, 624, 645, 635, 615, 645, 635, 350, 350, 650, 680, 650, 580,
        1010, 664, 655, 665, 705, 539, 529, 675, 715, 280, 535, 663, 479, 885, 735, 705,
        625, 705, 655, 645, 558, 705, 664, 956, 651, 611, 585, 363, 386, 363, 602, 612,
        500, 535, 595, 515, 595, 555, 389, 575, 595, 257, 257, 531, 317, 833, 585, 585,
        595, 595, 389, 536, 409, 585, 527, 757, 500, 519, 466, 398, 330, 398, 682,
    ];

    private static readonly short[] Latin =
    [
        664, 664, 664, 664, 664, 664, 968, 665, 539, 539, 539, 539, 280, 280, 280, 280,
        705, 735, 705, 705, 705, 705, 705, 610, 705, 705, 705, 705, 705, 611, 635, 665,
        535, 535, 535, 535, 535, 535, 833, 515, 555, 555, 555, 555, 257, 257, 257, 257,
        635, 585, 585, 585, 585, 585, 585, 600, 585, 585, 585, 585, 585, 519, 595, 519,
    ];
}
