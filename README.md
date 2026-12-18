# DotPad PowerPoint Bridge

English | [한국어](README.ko.md)

**[Download the latest Windows x64 ZIP](https://github.com/jooyoungseo/dotpad-powerpoint-bridge/releases/latest/download/DotPadPowerPointBridge-win-x64.zip)** · [Release notes and SHA-256](https://github.com/jooyoungseo/dotpad-powerpoint-bridge/releases/latest)

No build or installer required. Extract the whole ZIP, then run `DotPadPowerPointBridge.exe` inside the extracted folder.

Present from Microsoft PowerPoint for Windows with a DotPad X. The bridge shows the current slide, the next slide and your speaker notes in braille on the DotPad, and the DotPad's keys move the presentation.

```text
PowerPoint  <->  DotPadPowerPointBridge.exe  <->  DotPad Windows SDK 3.0.2  <->  DotPad X
```

- It is a separate, portable program. There is no installer, no administrator rights, no PowerPoint add-in and no macro. Your presentation file is never changed or saved.
- It uses no browser, no local web server and no Web Bluetooth.
- Your screen reader's speech can stay on while you present.
- The interface is in English or Korean. It follows the Windows display language, and you can change it in the settings.
- It keeps the cell layout, keys, status line and timer rules of [jy-a11y](https://github.com/jooyoungseo/jy-a11y), a DotPad presenter tool for Reveal.js slides.

## What you need

- Windows 10 or 11, 64-bit.
- Microsoft PowerPoint for Windows (the desktop program). PowerPoint for the web and PowerPoint for Mac are not supported.
- A DotPad X: a graphic area of 30 by 10 cells (60 by 40 pins) and a 20-cell braille line.
- Bluetooth or USB.
- The Microsoft Visual C++ 2015–2022 Redistributable (x64). Most computers already have it. If it is missing, the program says so. Download: <https://aka.ms/vs/17/release/vc_redist.x64.exe>

## Install and start

1. Unpack the ZIP file and copy the whole `DotPadPowerPointBridge` folder to any place you like. The folder's path must not contain a comma.
2. Run `DotPadPowerPointBridge.exe`. The settings window opens.

Settings and logs are kept in `%LOCALAPPDATA%\DotPadPowerPointBridge`, so the program folder may be read-only. To remove the program, delete the folder you copied and that folder.

## First use

Every label in the settings window has an access key. The letters are the same in English and Korean.

1. Open your presentation in PowerPoint.
2. In section 1, Presentation, choose it in the list and press Follow selected presentation (Alt+F). If the list is empty, press Refresh list (Alt+R).
3. In section 2, DotPad connection, choose Bluetooth (Alt+B) or USB (Alt+U) and press Search (Alt+E). A Bluetooth search runs for 20 seconds.
4. Choose your DotPad in the list of devices found (Alt+D) and press Connect (Alt+C). The connection status box tells you when it is connected.
5. If you changed the braille table or the timer, press Save and close (Alt+V). Otherwise press Escape.
6. Start the slide show in PowerPoint (F5). The DotPad shows the current slide and the next slide.

The program never connects to a device by itself and never reconnects by itself. If another program is using the DotPad (a screen reader's braille driver, a browser), disconnect it there first: the bridge does not break another program's connection.

## DotPad keys

- F1 + F2: previous step. Animation steps are undone first; after that, the previous slide.
- F3 + F4: next step. The remaining animation steps come first; after that, the next slide.
- Left panning + F1 + F2: first slide. Right panning + F3 + F4: last slide. In a slide show these are the first and last slides the show really presents (hidden slides are skipped; a custom show uses its own order).
- Left panning or right panning alone: one page back or forward. In previews this pages the current slide only; in notes mode it pages the notes.
- **F2 + F3 together:** switch between the default split view and the current slide alone. Press again to switch back. From notes this returns to the other preview layout.
- F2 or F3 alone: page backward or forward through the next slide in split view only.
- Left panning + F2 + F3 + F4: speaker notes on or off. On a slide without notes the DotPad vibrates twice and the previews stay.
- Left panning + F1 + F3 + F4: timer start, pause, resume.
- F1 alone and F4 alone do nothing.

A chord runs once, after you release all its keys. Chords that include a panning key need a device that reports each key separately; the connection status box says "individual key events in use" when that is the case.

You can also move through the slides with the keyboard, a mouse or a remote. The DotPad follows.

## What the DotPad shows

Split view (the default):

- Top: the current slide, 5 lines of 20 cells.
- Middle: one divider line.
- Bottom: the next slide, 2 lines of 20 cells.
- Content that an animation has not shown yet is never displayed early.

Current slide only (F2 + F3): all 8 lines of 20 cells show the current slide, without a divider or next slide. Pan left or right to read it. The status line and timer are unchanged. The layout stays selected across slides until you switch back or reconnect the DotPad.

Notes mode: your speaker notes, 8 lines of 20 cells. Leaving notes with the notes chord restores the selected layout.

Text keeps its structure where it can: title, paragraphs, lists, indentation, line breaks, centered and right-aligned lines. Lines break between words. Pictures and charts are read from their alternative text; decorative pictures, footers, dates and slide numbers are skipped.

When the slide changes, all reading positions go back to the first page. When only an animation step changes, they stay where they are.

The 20-cell status line:

- The time on a 12-hour clock as `hhmm`, a space, then current slide / total. Example: `0930 3/16`.
- Digits are lowered digits without a number sign (1 is dot 2, 2 is dots 2-3, 3 is dots 2-5, 4 is dots 2-5-6, 5 is dots 2-6, 6 is dots 2-3-5, 7 is dots 2-3-5-6, 8 is dots 2-3-6, 9 is dots 3-5, 0 is dots 3-5-6). The slash is dots 3-4. This does not depend on the braille table.
- In a full-screen slide show, dots 1-2-4 come before the clock.
- While the timer runs or after it finishes, the last four cells show a progress bar. One cell fills for every 25 percent.

## Opening the settings again

- Press Ctrl+, (Ctrl and comma) while PowerPoint is in front. In other programs the key is left alone.
- Or start the program again: the running program shows its settings.
- Or use the DotPad PowerPoint Bridge icon in the notification area: Windows+B, arrow keys to the icon, Enter. Shift+F10 opens its menu (Open settings, Disconnect DotPad, Exit program).

Closing the settings puts the focus back where it was, normally in PowerPoint. The window never opens by itself during a presentation.

## Settings

The window has seven sections: Presentation, DotPad connection, Braille translation, Presentation timer, Current output, Reading order and advanced settings, DotPad keys.

- Save and close (Alt+V) saves the braille table, the Korean engine, the timer duration, the reading order, the language and the advanced settings.
- Cancel, Escape and the close button discard unsaved changes.
- Choosing a presentation, searching, connecting, switching notes and the timer buttons take effect at once.
- Important messages (a failed connection, a wrong value) are announced from the top of the window.

Language (Alt+Y, in section 6): Follow Windows, 한국어 (Korean) or English. Follow Windows means Korean when the Windows display language is Korean, and English otherwise. A change takes effect when you save; no restart is needed. The short messages written in braille on the DotPad follow the braille table, not this setting. The log is always in English.

Braille tables: English UEB contracted (the default), English UEB uncontracted, and Korean contracted braille. With an English table, Hangul is not replaced: it is written as undefined characters and the settings window warns you.

Timer: the duration is hours and minutes, `hh:mm`. `01:00` is one hour and `00:01` is one minute. Saving does not start the timer; the DotPad chord or the button does. The DotPad gives one, two, three and four short vibrations at 25, 50, 75 and 100 percent. Paused time is not counted.

## Limits

- Supported: PowerPoint for Windows and the DotPad X. Other DotPad sizes are disconnected right after they connect.
- PowerPoint and the bridge must run at the same privilege level. If PowerPoint runs as administrator, so must the bridge.
- A presentation opened in Protected View cannot be followed until you enable editing.
- Followed animations: appear on click, by paragraph, disappear on click, with or after the previous effect, and going back. Not followed exactly: effects triggered by clicking a shape, charts and SmartArt shown element by element, and rewind after playing. On such slides nothing is shown early, and the DotPad says that some animations are not tracked.
- Charts are read from their alternative text or title only, not their data.
- The program was developed without a device and has since been used with one DotPad 320X over Bluetooth. Not every device-dependent behavior has been checked on hardware.

The full list, with what was and was not verified, is in [Supported scope and known limits](docs/지원-범위와-제한.md) (in Korean).

## Troubleshooting

- The presentation list is empty: open a presentation in PowerPoint, then press Refresh list.
- The DotPad SDK could not be loaded: install the Visual C++ Redistributable (x64). The files `DotPadSDK-3.0.2.dll`, `TTBEngine.dll`, `MeCab.dll`, `liblouis.dll` and the `tables` folder must be next to the program.
- It does not connect: check that the device is on, that Bluetooth is on, and that no other program is connected to the DotPad. After 30 seconds (15 for USB) the program tells you why it gave up.
- PowerPoint is not responding: close the dialog box that is open in PowerPoint.
- Ctrl+, does not open the settings: start the program again or use the tray icon. The log always records which window came to the front, whether it was PowerPoint, and whether Windows let the program register Ctrl+, so the cause can be found afterwards.
- Logs: Open log folder (Alt+J) in section 6. By default the log contains no slide text and no notes.

## Privacy

Your slides never leave the computer: all braille translation is done locally. The log holds no slide text or notes unless you turn on content logging to investigate a problem. For the Ctrl+, shortcut the log records the window that came to the front as a window number and a process number, and whether it was PowerPoint. It never records another program's name or a window title. Log files are kept for seven days.

## Documents

The detailed documents are in Korean.

- [User manual](docs/사용설명서.md)
- [Supported scope and known limits](docs/지원-범위와-제한.md)
- [Third-party notices](THIRD-PARTY-NOTICES.md)

## License

The bridge's own source code is under the MIT License. The package also contains the DotPad Windows SDK, liblouis and its tables, MeCab and the .NET runtime. Each keeps its own license: see the third-party notices.

<!-- developers -->

## For developers

Every push to `main` triggers a Windows x64 build. After the automated tests pass (excluding those requiring desktop PowerPoint), GitHub Actions publishes a portable ZIP and its SHA-256 checksum for that commit. The release tag identifies the version; the asset name stays the same so the download link above always points to the latest release.

Source layout:

- `src/DotPadBridge.Core`: logic that is tested without a device or PowerPoint. Braille cells, status line, layout, reading order, animation visibility, key chords, timer, buffers, output scheduling, the engine, settings, the decision when Ctrl+, is registered (`Hotkey`), and the interface texts (`Localization`).
- `src/DotPadBridge.Windows`: bindings for the DotPad SDK and liblouis, the device transport, the PowerPoint COM adapter, sound, the STA worker.
- `src/DotPadBridge.App`: the WPF settings window, the Ctrl+, hotkey, the tray icon, single instance.
- `tests/`: Core unit tests, native, transport and PowerPoint integration tests, the test deck builder.
- `tools/`: `build.ps1`, `fetch-sdk.ps1`, developer tools (SDK and translation probes, PowerPoint measurements, the UI Automation audit).
- `testdata/`: the translation corpus, the web version's reference output, measurement results.
- `third_party/`: the DotPad SDK that `fetch-sdk.ps1` downloads. The binaries are not in the repository.

Build, test and package:

```powershell
pwsh tools\build.ps1 -InstallSdk   # once: installs the .NET 10 SDK for the current user
pwsh tools\build.ps1               # build, all tests, self-contained publish, ZIP
pwsh tools\build.ps1 -SkipPowerPointTests
```

The tests in the `PowerPoint` category and the UI audit open real windows and send keys. Run them when nobody is using the computer.

Interface texts live in `src/DotPadBridge.Core/Localization`: `TextId.cs` lists them, `UiText.English.cs` and `UiText.Korean.cs` hold the wording. A unit test fails when a text is missing in one language, when placeholders differ, or when an access key is not the same letter in both.

More documents (in Korean):

- [Research and design decisions](docs/조사-및-설계.md)
- [Test results](docs/테스트-결과.md)
- [Build, test and distribution](docs/빌드-및-배포.md)

The MIT License text is in [LICENSE](LICENSE).
