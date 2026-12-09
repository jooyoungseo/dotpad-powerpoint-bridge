<#
.SYNOPSIS
  Builds the manual test deck for speaker notes and incremental bullets.

.DESCRIPTION
  Writes testdata\generated\bridge-test-notes-bullets.pptx through PowerPoint itself:
  paragraph-by-paragraph builds are authored by PowerPoint (officecli animates whole
  shapes only). The text is English to match the default braille table (en-ueb-g2);
  the Korean decks made by "DevTools make-test-decks" need the Korean table.

  Slides: 1 title + notes, 2 bullets revealed one click at a time (a sub bullet arrives
  with its parent) + notes longer than one DotPad page, 3 no notes, 4 last slide + notes.

  A PowerPoint that is already running is reused and left running. A PowerPoint started
  here is closed again. No existing presentation is touched.

.EXAMPLE
  pwsh tools\make-manual-test-deck.ps1
#>
[CmdletBinding()]
param(
    [string]$Path
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
if (-not $Path) { $Path = Join-Path $Root 'testdata\generated\bridge-test-notes-bullets.pptx' }
$Path = [IO.Path]::GetFullPath($Path)
New-Item -ItemType Directory -Force (Split-Path $Path) | Out-Null

# Constants: docs\reference\powerpoint-typelib.txt
$msoFalse = 0
$ppLayoutTitle = 1
$ppLayoutText = 2
$msoAnimEffectAppear = 1
$msoAnimateTextByFirstLevel = 2
$msoAnimTriggerOnPageClick = 1
$msoAnimTriggerWithPrevious = 2
$ppSaveAsOpenXMLPresentation = 24

function Set-Paragraphs($shape, [string[]]$paragraphs) {
    $shape.TextFrame.TextRange.Text = ($paragraphs -join "`r")
}

function Set-Notes($slide, [string[]]$paragraphs) {
    Set-Paragraphs $slide.NotesPage.Shapes.Placeholders.Item(2) $paragraphs
}

$wasRunning = [bool](Get-Process POWERPNT -ErrorAction SilentlyContinue)
$app = New-Object -ComObject PowerPoint.Application
$pres = $app.Presentations.Add($msoFalse)   # no window
try {
    $slides = $pres.Slides

    $s1 = $slides.Add(1, $ppLayoutTitle)
    Set-Paragraphs $s1.Shapes.Placeholders.Item(1) 'DotPad bridge test'
    Set-Paragraphs $s1.Shapes.Placeholders.Item(2) 'Speaker notes and incremental bullets'
    Set-Notes $s1 @(
        'Notes for slide 1.',
        'Left panning with F2, F3 and F4 switches between the slide preview and these notes.'
    )

    $s2 = $slides.Add(2, $ppLayoutText)
    Set-Paragraphs $s2.Shapes.Placeholders.Item(1) 'Incremental bullets'
    $body = $s2.Shapes.Placeholders.Item(2)
    Set-Paragraphs $body @(
        'Apples appear on click 1',
        'Bananas appear on click 2',
        'Bread comes with bananas',
        'Cherries appear on click 3'
    )
    $body.TextFrame.TextRange.Paragraphs(3, 1).IndentLevel = 2
    [void]$s2.TimeLine.MainSequence.AddEffect($body, $msoAnimEffectAppear, $msoAnimateTextByFirstLevel, $msoAnimTriggerOnPageClick, -1)
    Set-Notes $s2 @(
        'Notes for slide 2.',
        'Before the first click the DotPad shows only the title.',
        'F3 with F4 shows one more bullet. F1 with F2 goes one step back.',
        'The bread line is a sub bullet. It arrives together with bananas.',
        'These notes are long on purpose. They need more than one page of eight lines, so use the panning keys to turn the page.',
        'End of the notes for slide 2.'
    )

    $s3 = $slides.Add(3, $ppLayoutText)
    Set-Paragraphs $s3.Shapes.Placeholders.Item(1) 'No notes here'
    Set-Paragraphs $s3.Shapes.Placeholders.Item(2) @(
        'The notes keys vibrate twice',
        'The slide preview stays'
    )

    $s4 = $slides.Add(4, $ppLayoutTitle)
    Set-Paragraphs $s4.Shapes.Placeholders.Item(1) 'The end'
    Set-Paragraphs $s4.Shapes.Placeholders.Item(2) 'No next slide, so the lower two lines stay empty'
    Set-Notes $s4 @(
        'Notes for slide 4.',
        'This is the last slide.'
    )

    # The build must be what the bridge expects: one click per first-level paragraph,
    # the sub bullet "with previous". Fail here instead of handing over a wrong deck.
    $seq = $s2.TimeLine.MainSequence
    $triggers = @(1..$seq.Count | ForEach-Object { [int]$seq.Item($_).Timing.TriggerType })
    $expected = @($msoAnimTriggerOnPageClick, $msoAnimTriggerOnPageClick, $msoAnimTriggerWithPrevious, $msoAnimTriggerOnPageClick)
    if (($triggers -join ',') -ne ($expected -join ',')) {
        throw "Slide 2 build is not one click per bullet: triggers $($triggers -join ',') (expected $($expected -join ','))."
    }

    $pres.SaveAs($Path, $ppSaveAsOpenXMLPresentation)
    Write-Host "Wrote $Path ($($slides.Count) slides; slide 2: $($seq.Count) effects, triggers $($triggers -join ','))"
}
finally {
    $pres.Close()
    if (-not $wasRunning -and $app.Presentations.Count -eq 0) { $app.Quit() }
    [void][Runtime.InteropServices.Marshal]::ReleaseComObject($pres)
    [void][Runtime.InteropServices.Marshal]::ReleaseComObject($app)
    [GC]::Collect()
    [GC]::WaitForPendingFinalizers()
}
