using DotPadBridge.Testing;

namespace DotPadBridge.DevTools;

/// <summary>Writes the application icon: a six-dot braille cell (dots 1-2-4-5 raised) as PNG-in-ICO.</summary>
internal static class IconWriter
{
    public static int Run(string[] args)
    {
        string path = args.Length > 0 ? args[0] : Path.Combine(TranslatorComparison.FindProjectRoot(), "src", "DotPadBridge.App", "Assets", "bridge.ico");
        int[] sizes = [16, 24, 32, 48, 256];
        var images = sizes.Select(Frame).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        using var w = new BinaryWriter(stream);
        w.Write((short)0);
        w.Write((short)1);
        w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((short)1);
            w.Write((short)32);
            w.Write(images[i].Length);
            w.Write(offset);
            offset += images[i].Length;
        }

        foreach (byte[] image in images)
        {
            w.Write(image);
        }

        Console.WriteLine($"Icon written to {path}");
        return 0;
    }

    private static byte[] Frame(int size)
    {
        // 2 x 3 dot grid; raised dots 1, 2, 4, 5 (a "g"), lowered dots 3 and 6 as outlines.
        bool[] raised = [true, true, false, true, true, false]; // dots 1,2,3 (left), 4,5,6 (right)
        double cell = size / 8.0;
        return PngWriter.FromPixels(size, size, (x, y) =>
        {
            for (int column = 0; column < 2; column++)
            {
                for (int row = 0; row < 3; row++)
                {
                    double cx = size * (column == 0 ? 0.33 : 0.67);
                    double cy = size * (0.22 + row * 0.28);
                    double d = Math.Sqrt((x + 0.5 - cx) * (x + 0.5 - cx) + (y + 0.5 - cy) * (y + 0.5 - cy));
                    bool on = raised[column * 3 + row];
                    if (on ? d <= cell : Math.Abs(d - cell * 0.8) <= Math.Max(0.6, cell * 0.18))
                    {
                        return on ? ((byte)255, (byte)255, (byte)255) : ((byte)150, (byte)170, (byte)200);
                    }
                }
            }

            return ((byte)20, (byte)50, (byte)110);
        });
    }
}
