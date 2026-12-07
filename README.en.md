[🇫🇷 Français](README.md) | 🇬🇧 English

# CSV Analyser

**A Windows tool to explore, measure and lay out CSV measurement files, even very large ones, without writing a line of code.**

![Overview: three stacked graphs, an annotated zone and marker, measurements between two cursors](docs/images/vue-generale.png)

*The screenshots show the interface in French; it is also available in English (Paramètres → Langue).*

## Why this application

For years I have worked with CSV files from test benches and data loggers: dozens of columns, hundreds of thousands of rows. To look at them I used a small in-house application. It did the job for a first glance, but it quickly showed its limits: no clean way to overlay quantities with different units, to compare two zones, to compute a curve from the others…

As soon as the analysis went a bit further, I switched to Python. It is powerful, but getting a readable, presentable chart means rewriting code every time and tuning the axes, colors and legends. A lot of time spent on the layout rather than on the data.

Today, thanks to *vibe coding* (AI-assisted development, here with Claude), I was able to build the application I had been dreaming of: open the file, tick the curves, arrange them, measure, compute, and the result is ready to be copied into a report.

I am quite happy with this first version. I hope it can help other people who also spend their days in measurement files.

## What it can do

### Open large files, whatever their format
- Files of **several hundred MB** (about 1 s for 400 MB) with a hundred columns or so.
- Automatic detection of the delimiter (`;` `,` tab `|`), decimal comma or point, encoding, an optional file header, a units row or units in brackets (`Speed [rpm]`).
- Date or timestamp columns become a time axis in seconds; the absolute date is still shown under the cursor.
- An import assistant for the files the automatic detection gets wrong.
- Drag and drop a file onto the window, recent files list.

### Lay out without effort
- **Stacked graphs** or graphs in **columns** (up to 4) sharing the same X axis; drag and drop a curve from one graph to another.
- **Several Y axes** per graph: one unit per axis, automatically, on the left or right, with zero alignment if needed.
- For each curve: name, unit, color, width, dashes, markers (one per point or spaced), opacity, drawing order.
- Graph titles, movable legends, adjustable grid, five themes (light, dark, oscilloscope, midnight blue, print).
- Copy or save the image of one graph or of all graphs, as PNG or JPEG, at the resolution you want.

### Measure like on an oscilloscope
- A **cursor** that follows the mouse and shows the value of each curve, grouped by graph.
- **Two cursors X1 / X2**: values at both points, difference, min, max, mean, RMS, peak-to-peak of each curve between them.
- **Two cursors Y1 / Y2** on an axis to read a difference in height.
- **Annotations**: markers, highlighted zones, notes attached to a point of a curve. They stay on the same samples whatever X axis is chosen.

### Compute new curves

![Computed curves: power, efficiency, energy, vibration level](docs/images/calculs.png)

<img src="docs/images/formule.png" alt="Formula editor" width="310" align="right">

- **Formulas** between curves: `[Torque] * [Speed] * 2 * pi / 60`, math functions, comparisons, `if(…)` conditions.
- **Filters**: moving average, low-pass and high-pass (optionally zero-phase), derivative, integral — against time in the unit of your choice, the row number or another curve.
- A computed curve behaves like a column of the file: it can be plotted, measured, exported, used in another formula, or even become the X axis (for example `t / 60` for a time in minutes).

<br clear="right">

### Frequency analysis

![FFT spectrum with the main peaks](docs/images/spectre.png)

- **Spectrum (FFT)** of the chosen curves, over the view, between the cursors or over the whole recording.
- Hann, flat-top or rectangular window, linear amplitude or dB.
- The **5 main peaks** of each curve are numbered and listed; a click zooms on them.

### Pick up your work where you left it
- **Undo / redo** (Ctrl+Z / Ctrl+Y) on everything: zoom, styles, curves, graphs, annotations.
- The layout of each file comes back automatically when it is reopened.
- **Projects** (`.json`): the CSV file and its whole layout, reopened with a double-click.
- **Reusable configurations**: the same layout applied to another recording with the same columns.
- **Compare files** on the same graphs, or open files **end to end** (a recording stopped then resumed); the **Files** window manages them: short name, display, colors, line, offset, files appended or separated by drag and drop.
- **CSV export** of all or part of the data (visible zone, between the cursors), computed curves included.

### And also
- French or English interface.
- Adjustable interface size and graph text size (handy on a large screen or in a presentation).
- Zoom with the wheel, with a rectangle, per axis; click an axis bound to type it.
- Customizable keyboard shortcuts.

## Installation

1. Download `CSV-Analyser.exe` from the [Releases](https://github.com/rodolpheGiammatteo/CSV_analyser/releases) page.
2. Run it. That's all: no installer, nothing else to install (the file contains everything it needs, hence its size of about 75 MB).

Windows 10 or 11, 64-bit. On first launch, Windows SmartScreen may show "Unknown publisher": *More info* then *Run anyway*.

## Try it with the example

The [`exemples`](exemples) folder contains a fictitious recording of an engine test bench (`Banc moteur.csv`: speed, torque, current, temperatures, vibration…) and three ready-to-open projects:

| Project | What it shows |
|---|---|
| `Essai banc moteur.json` | Stacked graphs, two Y axes, annotations, measurements between cursors |
| `Calculs banc moteur.json` | Computed curves in two columns: power, efficiency, energy, vibration level |
| `Vibration banc moteur.json` | Zoom with markers; open *Calculs → Spectre (FFT)* (*Calculations → Spectrum (FFT)*) to see the harmonics |

Open a project with the *Fichier* (*File*) button or by dropping it onto the window; the CSV is found next to it.

## Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build CsvAnalyser.sln
dotnet test CsvAnalyser.sln
dotnet run --project src/CsvAnalyser.App -- "path\file.csv"
```

To produce the standalone exe:

```powershell
dotnet publish src/CsvAnalyser.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
```

Built with WPF (.NET 10), [ScottPlot 5](https://scottplot.net), [WPF-UI](https://github.com/lepoco/wpfui) and [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet).

## License

CSV Analyser is free software, distributed under the [GNU GPL v3](LICENSE) license.

You may use it freely, including professionally, study it, modify it and redistribute it. Any redistributed version, modified or not, must stay under the same license and come with its source code.

The libraries used keep their own license (MIT for ScottPlot, WPF-UI, CommunityToolkit and .NET).
