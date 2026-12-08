using System.Windows;
using CommunityToolkit.Mvvm.Input;
using CsvAnalyser.Core.Analysis;
using CsvAnalyser.Core.Configuration;
using CsvAnalyser.Core.Data;

namespace CsvAnalyser.App.ViewModels;

/// <summary>What the computed-curve window is asked to edit: a new curve (optionally from a source) or an existing one.</summary>
public sealed record ComputedCurveRequest(ChannelItemViewModel? Editing, ChannelItemViewModel? Source);

/// <summary>Computed curves (formulas and filters) and the spectrum window.</summary>
public partial class MainViewModel
{
    public event EventHandler<ComputedCurveRequest>? ComputedCurveRequested;

    /// <summary>Opens the spectrum window, for a graph's curves (null = the plotted curves).</summary>
    public event EventHandler<GraphViewModel?>? SpectrumRequested;

    /// <summary>The fitting window is asked for, starting on that curve (or the first plotted one).</summary>
    public event EventHandler<ChannelItemViewModel?>? FitRequested;

    public IEnumerable<ChannelItemViewModel> ComputedChannels => Channels.Where(c => c.IsComputed);

    [RelayCommand]
    private void NewComputed(ChannelItemViewModel? source)
    {
        if (Dataset is null)
            ShowNeedsFile();
        else
            ComputedCurveRequested?.Invoke(this, new ComputedCurveRequest(null, source));
    }

    [RelayCommand]
    private void EditComputed(ChannelItemViewModel? item)
    {
        if (item?.IsComputed == true)
            ComputedCurveRequested?.Invoke(this, new ComputedCurveRequest(item, null));
    }

    [RelayCommand]
    private void DeleteComputed(ChannelItemViewModel? item)
    {
        if (item is not null)
            DeleteComputedCurves([item]);
    }

    /// <summary>
    /// Deletes the computed curves among <paramref name="items"/> (file columns are skipped) after one confirmation;
    /// refused while a computed curve outside them uses one of them.
    /// </summary>
    public void DeleteComputedCurves(IReadOnlyList<ChannelItemViewModel> items)
    {
        var doomed = items.Where(i => i.Definition is not null).Distinct().ToList();
        if (doomed.Count == 0)
        {
            if (items.Count > 0)
                StatusText = L.T("Seules les courbes calculées peuvent être supprimées (les colonnes du fichier se décochent).");
            return;
        }
        var users = ComputedChannels.Where(c => !doomed.Contains(c) && doomed.Any(d => UsesCurve(c.Definition!, d)))
            .Select(c => c.Name).ToList();
        if (users.Count > 0)
        {
            string used = doomed.Count == 1
                ? L.F("« {0} » est utilisée par : {1}.\nSupprimez ou modifiez d'abord ces courbes.", doomed[0].Name, string.Join(", ", users))
                : L.F("Ces courbes sont utilisées par : {0}.\nSupprimez ou modifiez d'abord ces courbes.", string.Join(", ", users));
            MessageBox.Show(used, L.T("Suppression impossible"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string question = doomed.Count == 1
            ? L.F("Supprimer la courbe calculée « {0} » ?", doomed[0].Name)
            : L.F("Supprimer les {0} courbes calculées sélectionnées ?\n\n{1}", doomed.Count, string.Join("\n", doomed.Select(d => d.Name)));
        if (MessageBox.Show(question, L.T("Supprimer"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        _suppressPlotEvents = true;
        try
        {
            foreach (var item in doomed)
            {
                item.IsPlotted = false;
                Channels.Remove(item);
            }
            RemoveEmptyGraphs();
        }
        finally
        {
            _suppressPlotEvents = false;
        }
        RaisePlotChanged(PlotChange.Curves);
        StatusText = doomed.Count == 1
            ? L.F("Courbe calculée supprimée : {0}", doomed[0].Name)
            : L.F("{0} courbes calculées supprimées", doomed.Count);
        // Their notes have nothing to point at any more (Ctrl+Z brings both back).
        var notes = Annotations.Where(a => a.Curve is { } c && doomed.Contains(c)).ToList();
        foreach (var note in notes)
            Annotations.Remove(note);
        if (notes.Count > 0)
        {
            AnnotationsChanged();
            StatusText += " " + L.F("({0} note(s) supprimée(s))", notes.Count);
        }
    }

    [RelayCommand]
    private void DuplicateCurve(ChannelItemViewModel? item)
    {
        if (item is not null)
            DuplicateCurves([item]);
    }

    /// <summary>
    /// Copies of curves: a computed curve gets the same calculation, a file column becomes the formula
    /// « [column] »; the copy is named « … (copie) », keeps the style and graph and comes right after the computed curves.
    /// A curve of an added file gives a copy computed on that file.
    /// </summary>
    public void DuplicateCurves(IReadOnlyList<ChannelItemViewModel> items)
    {
        if (Dataset is null || items.Count == 0)
            return;
        var copies = new List<string>();
        foreach (var item in items)
        {
            var def = item.Definition?.Clone() ?? new ComputedCurveConfig
            {
                Kind = ComputedCurveConfig.Formula,
                Expression = "[" + item.Channel.SourceName + "]",
                File = item.IsCompared ? item.Source!.Index : null,
            };
            def.Name = CopyName(item.Name);
            def.Unit = item.Unit;
            double[] values;
            try
            {
                values = ComputeValues(def);
            }
            catch (Exception ex) when (ex is FormulaException or InvalidOperationException or ArgumentException)
            {
                StatusText = L.F("« {0} » n'a pas pu être dupliquée : {1}", item.Name, ex.Message);
                return;
            }
            var copy = CreateComputedItem(def, values);
            _suppressPlotEvents = true;
            try
            {
                CopyStyle(item, copy);
                Channels.Insert(ComputedChannels.Count(), copy);
                if (item.IsPlotted)
                    copy.IsPlotted = true;
            }
            finally
            {
                _suppressPlotEvents = false;
            }
            copies.Add(def.Name);
        }
        RaisePlotChanged(PlotChange.Curves);
        StatusText = copies.Count == 1
            ? L.F("Courbe dupliquée : {0}", copies[0])
            : L.F("{0} courbes dupliquées", copies.Count);
    }

    /// <summary>« name (copie) », « name (copie 2) »… whichever is free.</summary>
    private string CopyName(string name)
    {
        bool Taken(string candidate) => Channels.Any(c => c.Channel.SourceName == candidate || c.Name == candidate);
        string result = L.F("{0} (copie)", name);
        for (int k = 2; Taken(result); k++)
            result = L.F("{0} (copie {1})", name, k);
        return result;
    }

    private static void CopyStyle(ChannelItemViewModel from, ChannelItemViewModel to)
    {
        to.Graph = from.Graph;
        to.AxisChoice = from.AxisChoice;
        to.Line = from.Line;
        to.LineWidth = from.LineWidth;
        to.Marker = from.Marker;
        to.MarkerSize = from.MarkerSize;
        to.MarkerSpacing = from.MarkerSpacing;
        to.Opacity = from.Opacity;
        if (from.IsColorCustom)
            to.ColorHex = from.ColorHex;
        else
            to.Color = from.Color;
    }

    [RelayCommand]
    private void ShowFit(ChannelItemViewModel? curve)
    {
        if (Dataset is null)
            ShowNeedsFile();
        else
            FitRequested?.Invoke(this, curve);
    }

    [RelayCommand]
    private void ShowSpectrum(GraphViewModel? graph)
    {
        if (Dataset is null)
            ShowNeedsFile();
        else
            SpectrumRequested?.Invoke(this, graph);
    }

    /// <summary>
    /// Time used by the filters: the time column when it is ascending; when it goes back now and then (a clock
    /// resynced during the recording), that time stitched so it never decreases (<see cref="AscendingRuns.Stitch"/>);
    /// else the row number.
    /// </summary>
    public double[] TimeBase() => TimeBase(PrimarySource!);

    private double[] TimeBase(DataSource source)
    {
        var ds = source.Dataset;
        if (ds.Time?.Channel is { } time)
        {
            if (time.IsSortedAscending)
                return time.Values;
            if (AscendingRuns.IsMostlyAscending(time.Values))
                return AscendingRuns.Stitch(time.Values);
        }
        return RowNumbers(ds);
    }

    /// <summary><c>t</c> in a formula: the time column as it is (so <c>t / 60</c> matches the time axis), else the row number.</summary>
    private static double[] FormulaTime(DataSource source)
    {
        var ds = source.Dataset;
        return ds.Time?.Channel is { } time && (time.IsSortedAscending || AscendingRuns.IsMostlyAscending(time.Values))
            ? time.Values
            : RowNumbers(ds);
    }

    /// <summary><c>t</c> of formulas on that file (the fitting window uses it as X, so its model reads <c>t</c>).</summary>
    public double[] FormulaTimeOf(DataSource source) => FormulaTime(source);

    private static double[] RowNumbers(Dataset ds) => Enumerable.Range(0, ds.RowCount).Select(i => (double)i).ToArray();

    /// <summary>
    /// The variable of a filter, derivative or integral (<see cref="ComputedCurveConfig.Variable"/>): the time in the
    /// unit chosen, the row number, or another curve. The moving average and the filters need it ascending.
    /// </summary>
    private double[] VariableValues(ComputedCurveConfig def, bool needsAscending)
    {
        var source = SourceOf(def);
        if (def.Variable == ComputedCurveConfig.VariableRows)
            return RowNumbers(source.Dataset);
        if (def.Variable is { Length: > 0 } name)
        {
            var curve = FindCurve(name, source) ?? throw new InvalidOperationException(L.F("Courbe inconnue : « {0} ».", name));
            var values = curve.Channel.Values;
            if (!needsAscending || curve.Channel.IsSortedAscending)
                return values;
            if (AscendingRuns.IsMostlyAscending(values))
                return AscendingRuns.Stitch(values);
            throw new InvalidOperationException(L.F("« {0} » ne fait pas que croître : la moyenne glissante et les filtres ont besoin d'une variable croissante (la dérivée et l'intégrale s'en passent).", curve.Name));
        }
        var time = TimeBase(source);
        double seconds = ComputedCurveConfig.SecondsPer(def.TimeUnit);
        return !HasTimeBaseFor(source) || seconds == 1 ? time : time.Select(v => v / seconds).ToArray();
    }

    /// <summary>True when the filters work in seconds (else in rows), for the opened file.</summary>
    public bool HasTimeBase => PrimarySource is { } p && HasTimeBaseFor(p);

    /// <summary>True when the filters of curves computed on that file work in seconds (else in rows).</summary>
    public static bool HasTimeBaseFor(DataSource source) => source.Dataset.Time?.Channel is { } time
        && (time.IsSortedAscending || AscendingRuns.IsMostlyAscending(time.Values));

    /// <summary>The file a computed curve is computed on (<see cref="ComputedCurveConfig.File"/>).</summary>
    public DataSource SourceOf(ComputedCurveConfig def)
    {
        int file = def.File ?? 0;
        if (file <= 0)
            return PrimarySource ?? throw new InvalidOperationException(L.T("Aucun fichier ouvert."));
        return file < Sources.Count ? Sources[file] : throw new InvalidOperationException(L.T("Le fichier de cette courbe n'est plus ouvert."));
    }

    /// <summary>A curve of the opened file by column name, then by displayed name, then by "name [unit]".</summary>
    public ChannelItemViewModel? FindCurve(string name) => PrimarySource is { } p ? FindCurve(name, p) : null;

    /// <summary>
    /// A curve of that file by column name, then by displayed name, then by "name [unit]": a computed curve works on
    /// the rows of one file, so only its curves are candidates.
    /// </summary>
    public ChannelItemViewModel? FindCurve(string name, DataSource source)
    {
        bool Of(ChannelItemViewModel c) => (c.Source ?? PrimarySource) == source;
        return Channels.FirstOrDefault(c => Of(c) && c.Channel.SourceName == name)
            ?? Channels.FirstOrDefault(c => Of(c) && c.Name == name)
            ?? Channels.FirstOrDefault(c => Of(c) && c.LegendText == name);
    }

    /// <summary>
    /// A curve of another file named "[column — file]" (the file name without extension, as after the curve names),
    /// or null. Used by formulas, which read it at the time of their own file (<see cref="ReadOnTimeOf"/>).
    /// </summary>
    public ChannelItemViewModel? FindOtherFileCurve(string name, DataSource file)
    {
        int split = name.LastIndexOf(" — ", StringComparison.Ordinal);
        if (split <= 0)
            return null;
        string fileName = name[(split + 3)..].Trim();
        var other = Sources.FirstOrDefault(s => s != file && string.Equals(s.Name, fileName, StringComparison.OrdinalIgnoreCase));
        return other is null ? null : FindCurve(name[..split].Trim(), other);
    }

    /// <summary>A curve of that file, else of another file ("[column — file]").</summary>
    public ChannelItemViewModel? ResolveCurve(string name, DataSource file) => FindCurve(name, file) ?? FindOtherFileCurve(name, file);

    /// <summary>"[column]" for a curve of that file, "[column — file]" for a curve of another one.</summary>
    public string ReferenceFrom(ChannelItemViewModel item, DataSource file) =>
        (item.Source ?? PrimarySource) == file || item.Source is null
            ? $"[{item.Channel.SourceName}]"
            : $"[{item.Channel.SourceName} — {item.Source.Name}]";

    /// <summary>
    /// Time of a file on the common time line: its time (else its rows) plus its X offset, plus the gap between its
    /// start and the start of the opened file when both are dated — the same alignment as on the time axis.
    /// </summary>
    private double[] AlignedTime(DataSource source)
    {
        var time = TimeBase(source);
        double shift = source.Offset + source.TimeShift;
        return shift == 0 ? time : time.Select(v => v + shift).ToArray();
    }

    /// <summary>
    /// The values of a curve of another file read at each row of <paramref name="file"/>: interpolated between its two
    /// neighbouring samples, or its last value (<paramref name="previous"/>, prev(…) in a formula); NaN outside its range.
    /// </summary>
    private double[] ReadOnTimeOf(ChannelItemViewModel item, DataSource file, double[] fileTime, bool previous) =>
        Resampler.Resample(AlignedTime(item.Source!), item.Channel.Values, fileTime, previous);

    /// <summary>The formula of that definition reads curves of other files (recomputed when an offset changes).</summary>
    public bool UsesOtherFiles(ComputedCurveConfig def)
    {
        if (def.Kind != ComputedCurveConfig.Formula || Sources.Count < 2)
            return false;
        DataSource file;
        try
        {
            file = SourceOf(def);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        return TryVariables(def.Expression).Any(n => FindCurve(n, file) is null && FindOtherFileCurve(n, file) is not null);
    }

    /// <summary>
    /// A file moved (its X offset): the computed curves that read other files are computed again, and those that use
    /// them.
    /// </summary>
    private void RecomputeCrossFile() =>
        Recompute(ComputedChannels.Where(c => UsesOtherFiles(c.Definition!)).ToList(), includeRoots: true);

    /// <summary>
    /// Computes again <paramref name="roots"/> (when <paramref name="includeRoots"/>) and every computed curve that uses
    /// them, directly or through another one, each after the curves it uses whatever their order in the list.
    /// </summary>
    private void Recompute(IReadOnlyCollection<ChannelItemViewModel> roots, bool includeRoots)
    {
        var computed = ComputedChannels.ToList();
        var affected = new HashSet<ChannelItemViewModel>(roots);
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (var item in computed)
                if (!affected.Contains(item) && affected.Any(a => UsesCurve(item.Definition!, a)))
                    grew = affected.Add(item);
        }
        if (!includeRoots)
            affected.ExceptWith(roots);
        // The order is found before any replacement: UsesCurve compares with the items in the list.
        var order = InDependencyOrder(computed.Where(affected.Contains).ToList(), (a, b) => UsesCurve(a.Definition!, b));
        foreach (var item in order)
        {
            var def = item.Definition!;
            try
            {
                var replacement = CreateComputedItem(def, ComputeValues(def));
                replacement.Channel.DisplayName = item.Name;
                replacement.Channel.Unit = item.Unit;
                ReplaceItem(item, replacement);
            }
            catch (Exception ex) when (ex is FormulaException or InvalidOperationException or ArgumentException)
            {
                StatusText = L.F("« {0} » n'a pas pu être recalculée : {1}", item.Name, ex.Message);
            }
        }
    }

    /// <summary>
    /// <paramref name="items"/> reordered so that each one comes after those it uses (<paramref name="uses"/>(a, b): a
    /// uses b); otherwise in their order. A loop (never created) keeps the list order.
    /// </summary>
    internal static List<T> InDependencyOrder<T>(IReadOnlyList<T> items, Func<T, T, bool> uses)
    {
        var remaining = items.ToList();
        var ordered = new List<T>(items.Count);
        while (remaining.Count > 0)
        {
            int next = remaining.FindIndex(a => !remaining.Any(b => !ReferenceEquals(a, b) && uses(a, b)));
            if (next < 0)
                next = 0;
            ordered.Add(remaining[next]);
            remaining.RemoveAt(next);
        }
        return ordered;
    }

    /// <summary>Names of the curves a definition reads (formula variables, filtered curve, variable curve).</summary>
    private static IReadOnlyList<string> InputsOf(ComputedCurveConfig def) =>
        def.Kind == ComputedCurveConfig.Formula
            ? TryVariables(def.Expression)
            : [def.Source ?? "", def.Variable is { Length: > 0 } v && v != ComputedCurveConfig.VariableRows ? v : ""];

    private bool UsesCurve(ComputedCurveConfig def, ChannelItemViewModel item)
    {
        var inputs = InputsOf(def);
        DataSource source;
        try
        {
            source = SourceOf(def);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        return inputs.Any(n => ResolveCurve(n, source) == item);
    }

    private static IReadOnlyList<string> TryVariables(string? expression)
    {
        try
        {
            return Formula.Parse(expression ?? "").Variables;
        }
        catch (FormulaException)
        {
            return [];
        }
    }

    /// <summary>Computes the values of a definition; throws with a French message when impossible.</summary>
    public double[] ComputeValues(ComputedCurveConfig def)
    {
        int rows = SourceOf(def).Dataset.RowCount;
        if (def.FromRow is not { } from || def.ToRow is not { } to)
            return ComputeAll(def);
        from = Math.Clamp(from, 0, rows);
        to = Math.Clamp(to, from, rows);
        var all = ComputeAll(def, (from, to));
        var result = new double[all.Length];
        Array.Fill(result, double.NaN);
        Array.Copy(all, from, result, from, Math.Max(0, Math.Min(to, all.Length) - from));
        return result;
    }

    /// <summary>
    /// The values on every row; with <paramref name="range"/>, the filters, derivative and integral see only those rows
    /// (the rows outside are left to the caller).
    /// </summary>
    private double[] ComputeAll(ComputedCurveConfig def, (int From, int To)? range = null)
    {
        var file = SourceOf(def);
        var ds = file.Dataset;
        if (def.Kind == ComputedCurveConfig.Formula)
        {
            var formula = Formula.Parse(def.Expression ?? "");
            var t = FormulaTime(file);
            double[]? fileTime = null; // computed once, when a curve of another file is used
            return formula.Evaluate(ds.RowCount, (name, step) =>
            {
                if (FindCurve(name, file) is { } own)
                    return own.Channel.Values;
                if (name is "t" or "T")
                    return t;
                if (FindOtherFileCurve(name, file) is not { } other)
                    return null;
                fileTime ??= AlignedTime(file);
                try
                {
                    return ReadOnTimeOf(other, file, fileTime, step);
                }
                catch (ArgumentException)
                {
                    throw new InvalidOperationException(L.F("« {0} » : le temps de son fichier ne fait pas que croître, elle ne peut pas être lue sur le temps d'un autre fichier.", name));
                }
            });
        }

        var source = FindCurve(def.Source ?? "", file)?.Channel.Values
            ?? throw new InvalidOperationException(L.F("Courbe inconnue : « {0} ».", def.Source));
        bool needsAscending = def.Kind is not (ComputedCurveConfig.Derivative or ComputedCurveConfig.Integral);
        var time = VariableValues(def, needsAscending);
        if (range is { } r)
        {
            // Only the rows of the range: placed back at their rows, NaN elsewhere.
            var part = ComputeAll(def, r.From, r.To, time, source);
            var whole = new double[source.Length];
            Array.Fill(whole, double.NaN);
            Array.Copy(part, 0, whole, r.From, part.Length);
            return whole;
        }
        return ComputeAll(def, 0, source.Length, time, source);
    }

    private static double[] ComputeAll(ComputedCurveConfig def, int from, int to, double[] fullTime, double[] fullSource)
    {
        var time = from == 0 && to == fullTime.Length ? fullTime : fullTime[from..to];
        var source = from == 0 && to == fullSource.Length ? fullSource : fullSource[from..to];
        double p = def.Parameter ?? double.NaN;
        return def.Kind switch
        {
            ComputedCurveConfig.MovingAverage when p > 0 => SignalFilters.MovingAverage(time, source, p),
            ComputedCurveConfig.LowPass when p > 0 => SignalFilters.LowPass(time, source, p, def.ZeroPhase),
            ComputedCurveConfig.HighPass when p > 0 => SignalFilters.HighPass(time, source, p, def.ZeroPhase),
            ComputedCurveConfig.Derivative => SignalFilters.Derivative(time, source),
            ComputedCurveConfig.Integral => SignalFilters.Integral(time, source),
            ComputedCurveConfig.MovingAverage => throw new InvalidOperationException(L.T("La largeur de la moyenne doit être un nombre positif.")),
            ComputedCurveConfig.LowPass or ComputedCurveConfig.HighPass => throw new InvalidOperationException(L.T("La fréquence de coupure doit être un nombre positif.")),
            _ => throw new InvalidOperationException(L.F("Type de calcul inconnu : {0}.", def.Kind)),
        };
    }

    /// <summary>
    /// Creates a computed curve, or replaces <paramref name="editing"/> (keeping its style, graph and place).
    /// Returns an error message, or null when done.
    /// </summary>
    public string? AddOrReplaceComputed(ComputedCurveConfig def, ChannelItemViewModel? editing)
    {
        def.Name = def.Name.Trim();
        if (def.Name.Length == 0)
            return L.T("Donnez un nom à la courbe.");
        var clash = Channels.FirstOrDefault(c => c != editing
            && (c.Channel.SourceName == def.Name || c.Name == def.Name));
        if (clash is not null)
            return L.F("Une courbe s'appelle déjà « {0} ».", def.Name);
        if (editing is not null && UsesCurve(def, editing))
            return L.T("Une courbe ne peut pas se calculer à partir d'elle-même.");

        double[] values;
        try
        {
            values = ComputeValues(def);
        }
        catch (Exception ex) when (ex is FormulaException or InvalidOperationException or ArgumentException)
        {
            return ex.Message;
        }

        var item = CreateComputedItem(def, values);
        if (editing is null)
        {
            Channels.Insert(ComputedChannels.Count(), item);
            item.IsPlotted = true;
            StatusText = L.F("Courbe calculée ajoutée : {0}", def.Name);
        }
        else
        {
            RenameReferences([editing.Channel.SourceName, editing.Name], def.Name, editing);
            ReplaceItem(editing, item);
            RecomputeDependents(item);
            StatusText = L.F("Courbe calculée modifiée : {0}", def.Name);
        }
        return null;
    }

    /// <summary>
    /// A computed curve renamed in its settings window: its name becomes the name of its calculation, and the formulas
    /// and filters of the other computed curves that use it follow.
    /// </summary>
    public void ApplyComputedRename(ChannelItemViewModel item)
    {
        if (item.Definition is not { } def || !Channels.Contains(item))
            return;
        string name = item.Name.Trim();
        if (name.Length == 0 || name == def.Name)
            return;
        if (Channels.Any(c => c != item && (c.Channel.SourceName == name || c.Name == name)))
        {
            StatusText = L.F("Une courbe s'appelle déjà « {0} ».", name);
            return;
        }
        var renamedDef = def.Clone();
        renamedDef.Name = name;
        renamedDef.Unit = item.Unit;
        RenameReferences([def.Name, item.Channel.SourceName], name, item);
        ReplaceItem(item, CreateComputedItem(renamedDef, item.Channel.Values));
    }

    /// <summary>
    /// The other computed curves that use <paramref name="renamed"/> (by one of <paramref name="oldNames"/>) get
    /// <paramref name="newName"/> in their formula or as their filtered curve; their values do not change.
    /// </summary>
    private void RenameReferences(IReadOnlyList<string> oldNames, string newName, ChannelItemViewModel renamed)
    {
        var names = oldNames.Where(n => n.Length > 0 && n != newName).Distinct().ToList();
        if (names.Count == 0)
            return;
        foreach (var item in ComputedChannels.Where(c => c != renamed).ToList())
        {
            var def = item.Definition!;
            if (!UsesCurve(def, renamed))
                continue;
            var updated = def.Clone();
            if (updated.Kind == ComputedCurveConfig.Formula)
                foreach (var old in names)
                    updated.Expression = updated.Expression?.Replace("[" + old + "]", "[" + newName + "]", StringComparison.Ordinal);
            else
            {
                if (updated.Source is { } source && names.Contains(source))
                    updated.Source = newName;
                if (updated.Variable is { } variable && names.Contains(variable))
                    updated.Variable = newName;
            }
            var replacement = CreateComputedItem(updated, item.Channel.Values);
            replacement.Channel.DisplayName = item.Name;
            replacement.Channel.Unit = item.Unit;
            ReplaceItem(item, replacement);
        }
    }

    private ChannelItemViewModel CreateComputedItem(ComputedCurveConfig def, double[] values) =>
        new(new Channel(def.Name, values) { Unit = def.Unit.Trim() }, this) { Definition = def.Clone(), Source = SourceOf(def) };

    /// <summary>Puts <paramref name="replacement"/> in place of <paramref name="old"/>: same list position, graph, style, plotted state.</summary>
    private void ReplaceItem(ChannelItemViewModel old, ChannelItemViewModel replacement)
    {
        _suppressPlotEvents = true;
        try
        {
            CopyStyle(old, replacement);

            int index = Channels.IndexOf(old);
            Channels[index] = replacement;
            foreach (var note in Annotations.Where(a => a.Curve == old))
                note.Curve = replacement; // the notes stay on the edited curve
            int plotted = PlottedChannels.IndexOf(old);
            if (plotted >= 0)
            {
                PlottedChannels[plotted] = replacement;
                replacement.SetPlottedSilently(true);
            }
        }
        finally
        {
            _suppressPlotEvents = false;
        }
        RaisePlotChanged(PlotChange.Curves);
    }

    /// <summary>After an edit, the computed curves that use the edited one (directly or not) are computed again.</summary>
    private void RecomputeDependents(ChannelItemViewModel edited) => Recompute([edited], includeRoots: false);

    /// <summary>Configurations: removes the computed curves, then creates those of the configuration. Returns the errors.</summary>
    private List<string> RebuildComputed(IReadOnlyList<ComputedCurveConfig> definitions)
    {
        // Removed then put back: the X axis must not leave a computed curve in between.
        _xAxisSyncSuspended = true;
        try
        {
            return RebuildComputedCore(definitions);
        }
        finally
        {
            _xAxisSyncSuspended = false;
            SyncComputedXAxisOptions();
        }
    }

    private List<string> RebuildComputedCore(IReadOnlyList<ComputedCurveConfig> definitions)
    {
        // A curve whose definition did not change is kept as is (undo/redo stays fast on big files).
        static string Key(ComputedCurveConfig d) => System.Text.Json.JsonSerializer.Serialize(d);
        var previous = new Dictionary<string, ChannelItemViewModel>();
        foreach (var item in ComputedChannels.ToList())
        {
            previous.TryAdd(Key(item.Definition!), item);
            Channels.Remove(item);
        }
        var errors = new List<string>();
        bool recomputed = false; // a later curve may use one that was recomputed: recompute the rest too
        // Each one after the curves it uses (a curve may have been edited to read one listed below it), put back at
        // its place in the list.
        var position = definitions.Select((d, i) => (d, i)).ToDictionary(p => p.d, p => p.i, ReferenceEqualityComparer.Instance);
        var placed = new List<int>();
        void Insert(ComputedCurveConfig def, ChannelItemViewModel item)
        {
            int at = placed.Count(i => i < position[def]);
            placed.Add(position[def]);
            Channels.Insert(at, item);
        }
        var order = InDependencyOrder(definitions, (a, b) => InputsOf(a).Contains(b.Name));
        foreach (var def in order)
        {
            if (Channels.Any(c => c.Channel.SourceName == def.Name))
            {
                errors.Add(L.F("{0} (nom déjà pris)", def.Name));
                continue;
            }
            // A curve that reads other files depends on their offsets, which the configuration may have changed.
            if (!recomputed && !UsesOtherFiles(def) && previous.Remove(Key(def), out var kept))
            {
                Insert(def, kept);
                continue;
            }
            recomputed = true;
            try
            {
                Insert(def, CreateComputedItem(def, ComputeValues(def)));
            }
            catch (Exception ex) when (ex is FormulaException or InvalidOperationException or ArgumentException)
            {
                errors.Add(L.F("{0} (courbe calculée : {1})", def.Name, ex.Message));
            }
        }
        return errors;
    }
}
