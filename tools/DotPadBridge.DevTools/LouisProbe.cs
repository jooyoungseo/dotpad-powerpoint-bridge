using DotPadBridge.Windows.Louis;

namespace DotPadBridge.DevTools;

internal static class LouisProbe
{
    public static int Run(string[] args)
    {
        string dir = AppContext.BaseDirectory;
        var louis = LiblouisLibrary.Load(dir);
        Console.WriteLine($"liblouis version {louis.Version}, widechar={louis.CharSize} bytes");
        string tables = Path.Combine(dir, "tables");
        foreach (string table in new[] { "en-ueb-g2.ctb", "en-ueb-g1.ctb", "ko-g2.ctb", "ko-g1.ctb" })
        {
            byte[] list = LiblouisLibrary.EncodeTableList([Path.Combine(tables, "unicode.dis"), Path.Combine(tables, table)]);
            Console.WriteLine($"--- unicode.dis,{table}  check={louis.CheckTable(list)}");
            foreach (string text in SdkProbe.Corpus)
            {
                try
                {
                    byte[] cells = louis.Translate(list, text);
                    Console.WriteLine($"  {SdkProbe.Quote(text),-28} {cells.Length,3} cells  {SdkProbe.Hex(cells)}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  {SdkProbe.Quote(text),-28} EXCEPTION {ex.Message}");
                }
            }
        }

        return 0;
    }
}
