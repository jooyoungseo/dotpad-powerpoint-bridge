using System.IO.Compression;
using DotPadBridge.Windows.PowerPoint;

namespace DotPadBridge.Testing;

/// <summary>
/// Builds the integration-test decks through PowerPoint COM (officecli cannot create
/// paragraph builds, shape-click triggers or custom shows). Decks are written to a test
/// folder; user presentations are never touched. Constants: docs/reference/powerpoint-typelib.txt.
/// </summary>
public static class TestDeckBuilder
{
    private const int MsoTrue = -1, MsoFalse = 0;
    private const int LayoutTitle = 1, LayoutText = 2, LayoutTwoColumn = 3, LayoutTitleOnly = 11;
    private const int EffectAppear = 1, EffectFade = 10, EffectSpin = 61;
    private const int ByFirstLevel = 2, LevelNone = 0;
    private const int OnPageClick = 1, WithPrevious = 2, OnShapeClick = 4;
    private const int SaveAsOpenXml = 24;

    public const string MainDeck = "bridge-test-main.pptx";
    public const string SecondDeck = "bridge-test-second.pptx";
    public const string CustomShowName = "짧은 쇼";

    /// <summary>Custom show of slides 3, 4 and 6: its ends are not the ends of the file.</summary>
    public const string MiddleShowName = "가운데 쇼";

    /// <summary>Running PowerPoint, or a new instance (started = true) that the caller must quit.</summary>
    public static dynamic GetOrStartPowerPoint(out bool started)
    {
        object? running = ComInterop.TryGetRunningPowerPoint();
        started = running is null;
        return running ?? Activator.CreateInstance(Type.GetTypeFromProgID("PowerPoint.Application", throwOnError: true)!)!;
    }

    public static void BuildAll(dynamic app, string folder)
    {
        Directory.CreateDirectory(folder);
        string png = Path.Combine(folder, "bars.png");
        File.WriteAllBytes(png, PngWriter.Bars());
        BuildMain(app, Path.Combine(folder, MainDeck), png);
        BuildSecond(app, Path.Combine(folder, SecondDeck));
    }

    private static void SetText(dynamic shape, params string[] paragraphs) =>
        shape.TextFrame.TextRange.Text = string.Join("\r", paragraphs);

    private static void SetNotes(dynamic slide, string text) =>
        slide.NotesPage.Shapes.Placeholders(2).TextFrame.TextRange.Text = text;

    private static void BuildMain(dynamic app, string path, string png)
    {
        dynamic pres = app.Presentations.Add(MsoFalse);
        try
        {
            pres.PageSetup.SlideWidth = 960f;
            pres.PageSetup.SlideHeight = 540f;
            dynamic slides = pres.Slides;

            // 1. Title slide with notes
            dynamic s1 = slides.Add(1, LayoutTitle);
            SetText(s1.Shapes.Placeholders(1), "DotPad 브리지 테스트");
            SetText(s1.Shapes.Placeholders(2), "PowerPoint 발표 연동");
            SetNotes(s1, "첫 번째 슬라이드 노트입니다.");

            // 2. Bullets revealed paragraph by paragraph (level 2 travels with its parent)
            dynamic s2 = slides.Add(2, LayoutText);
            SetText(s2.Shapes.Placeholders(1), "목록과 단계 표시");
            dynamic body = s2.Shapes.Placeholders(2);
            SetText(body, "첫째 항목", "둘째 항목", "세부 항목", "셋째 항목");
            body.TextFrame.TextRange.Paragraphs(3, 1).IndentLevel = 2;
            s2.TimeLine.MainSequence.AddEffect(body, EffectAppear, ByFirstLevel, OnPageClick, -1);
            SetNotes(s2, "목록 슬라이드 노트: 항목을 하나씩 보여 줍니다.");

            // 3. Two columns plus a text box added last but placed between title and columns
            dynamic s3 = slides.Add(3, LayoutTwoColumn);
            SetText(s3.Shapes.Placeholders(1), "두 열 배치");
            SetText(s3.Shapes.Placeholders(2), "왼쪽 열 첫 줄", "왼쪽 열 둘째 줄");
            SetText(s3.Shapes.Placeholders(3), "오른쪽 열 첫 줄");
            dynamic middle = s3.Shapes.AddTextbox(1, 40f, 118f, 880f, 24f);
            SetText(middle, "중간 설명");
            dynamic foot = s3.Shapes.AddTextbox(1, 40f, 500f, 880f, 24f);
            SetText(foot, "아래 각주");
            float colTop = (float)s3.Shapes.Placeholders(2).Top;
            if (colTop < 150f)
            {
                // Keep the middle box clearly above both columns.
                s3.Shapes.Placeholders(2).Top = 160f;
                s3.Shapes.Placeholders(3).Top = 160f;
                s3.Shapes.Placeholders(2).Height = 320f;
                s3.Shapes.Placeholders(3).Height = 320f;
            }

            // 4. Group, table, pictures (one with alt text, one decorative)
            dynamic s4 = slides.Add(4, LayoutTitleOnly);
            SetText(s4.Shapes.Placeholders(1), "그룹, 표, 그림");
            dynamic g1 = s4.Shapes.AddTextbox(1, 40f, 140f, 380f, 40f);
            SetText(g1, "그룹 위");
            g1.Name = "GroupTop";
            dynamic g2 = s4.Shapes.AddTextbox(1, 40f, 200f, 380f, 40f);
            SetText(g2, "그룹 아래");
            g2.Name = "GroupBottom";
            s4.Shapes.Range(new object[] { "GroupTop", "GroupBottom" }).Group();
            dynamic table = s4.Shapes.AddTable(2, 2, 500f, 140f, 400f, 80f);
            table.Table.Cell(1, 1).Shape.TextFrame.TextRange.Text = "이름";
            table.Table.Cell(1, 2).Shape.TextFrame.TextRange.Text = "점수";
            table.Table.Cell(2, 1).Shape.TextFrame.TextRange.Text = "김";
            table.Table.Cell(2, 2).Shape.TextFrame.TextRange.Text = "90";
            dynamic picture = s4.Shapes.AddPicture(png, MsoFalse, MsoTrue, 500f, 300f, 200f, 120f);
            picture.AlternativeText = "막대 그래프: 세 개의 막대";
            dynamic decorative = s4.Shapes.AddPicture(png, MsoFalse, MsoTrue, 760f, 300f, 120f, 120f);
            decorative.AlternativeText = string.Empty;
            try
            {
                decorative.Decorative = MsoTrue;
            }
            catch
            {
                // older Office: empty alt text is enough
            }

            SetNotes(s4, "그룹 슬라이드 노트");

            // 5. Hidden slide
            dynamic s5 = slides.Add(5, LayoutText);
            SetText(s5.Shapes.Placeholders(1), "숨긴 슬라이드");
            SetText(s5.Shapes.Placeholders(2), "쇼에서 건너뜀");
            s5.SlideShowTransition.Hidden = MsoTrue;

            // 6. With-previous auto build, exit, emphasis and a shape-click trigger
            dynamic s6 = slides.Add(6, LayoutTitleOnly);
            SetText(s6.Shapes.Placeholders(1), "여러 효과");
            dynamic auto = s6.Shapes.AddTextbox(1, 40f, 140f, 880f, 40f);
            SetText(auto, "자동 표시");
            dynamic gone = s6.Shapes.AddTextbox(1, 40f, 200f, 880f, 40f);
            SetText(gone, "클릭하면 사라짐");
            dynamic spin = s6.Shapes.AddTextbox(1, 40f, 260f, 880f, 40f);
            SetText(spin, "강조 효과");
            dynamic trig = s6.Shapes.AddTextbox(1, 40f, 320f, 880f, 40f);
            SetText(trig, "트리거로 표시");
            dynamic seq = s6.TimeLine.MainSequence;
            seq.AddEffect(auto, EffectAppear, LevelNone, WithPrevious, -1);
            dynamic exit = seq.AddEffect(gone, EffectFade, LevelNone, OnPageClick, -1);
            exit.Exit = MsoTrue;
            seq.AddEffect(spin, EffectSpin, LevelNone, OnPageClick, -1);
            dynamic interactive = s6.TimeLine.InteractiveSequences.Add(-1);
            // AddTriggerEffect(pShape, effectId, trigger, pTriggerShape, bookmark, Level)
            interactive.AddTriggerEffect(trig, EffectAppear, OnShapeClick, auto, string.Empty, LevelNone);
            SetNotes(s6, "효과 슬라이드 노트");

            // 7. End
            dynamic s7 = slides.Add(7, LayoutTitle);
            SetText(s7.Shapes.Placeholders(1), "끝");
            SetText(s7.Shapes.Placeholders(2), "질문");

            pres.SlideShowSettings.NamedSlideShows.Add(CustomShowName, new int[] { (int)s1.SlideID, (int)s3.SlideID, (int)s7.SlideID });
            pres.SlideShowSettings.NamedSlideShows.Add(MiddleShowName, new int[] { (int)s3.SlideID, (int)s4.SlideID, (int)s6.SlideID });
            pres.SaveAs(path, SaveAsOpenXml);
        }
        finally
        {
            pres.Close();
        }
    }

    private static void BuildSecond(dynamic app, string path)
    {
        dynamic pres = app.Presentations.Add(MsoFalse);
        try
        {
            dynamic a = pres.Slides.Add(1, LayoutTitle);
            SetText(a.Shapes.Placeholders(1), "두 번째 발표");
            dynamic b = pres.Slides.Add(2, LayoutText);
            SetText(b.Shapes.Placeholders(1), "두 번째 발표 2쪽");
            SetText(b.Shapes.Placeholders(2), "다른 대상");
            pres.SaveAs(path, SaveAsOpenXml);
        }
        finally
        {
            pres.Close();
        }
    }
}

/// <summary>Writes a small RGB PNG (three bars) without image libraries.</summary>
public static class PngWriter
{
    public static byte[] Bars(int width = 60, int height = 40) => FromPixels(width, height, (x, y) =>
    {
        int bar = x / 20;
        bool filled = height - y <= (bar + 1) * 12;
        return filled ? ((byte)30, (byte)90, (byte)160) : ((byte)250, (byte)250, (byte)250);
    });

    public static byte[] FromPixels(int width, int height, Func<int, int, (byte R, byte G, byte B)> pixel)
    {
        var raw = new MemoryStream();
        for (int y = 0; y < height; y++)
        {
            raw.WriteByte(0); // filter: none
            for (int x = 0; x < width; x++)
            {
                var (r, g, b) = pixel(x, y);
                raw.WriteByte(r);
                raw.WriteByte(g);
                raw.WriteByte(b);
            }
        }

        var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            raw.Position = 0;
            raw.CopyTo(z);
        }

        var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        WriteBig(header, 0, width);
        WriteBig(header, 4, height);
        header[8] = 8;  // bit depth
        header[9] = 2;  // RGB
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", compressed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void WriteBig(byte[] buffer, int at, int value)
    {
        buffer[at] = (byte)(value >> 24);
        buffer[at + 1] = (byte)(value >> 16);
        buffer[at + 2] = (byte)(value >> 8);
        buffer[at + 3] = (byte)value;
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var length = new byte[4];
        WriteBig(length, 0, data.Length);
        s.Write(length);
        byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        var crc = new byte[4];
        WriteBig(crc, 0, (int)Crc32([.. typeBytes, .. data]));
        s.Write(crc);
    }

    private static uint Crc32(byte[] bytes)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        return ~crc;
    }
}
