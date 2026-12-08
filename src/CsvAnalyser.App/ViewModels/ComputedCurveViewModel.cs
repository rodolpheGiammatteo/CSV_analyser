#pragma warning disable MVVMTK0034 // fields set on purpose without change notification (initial values, suggestions)
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CsvAnalyser.Core.Analysis;
using CsvAnalyser.Core.Configuration;

namespace CsvAnalyser.App.ViewModels;

/// <summary>The computed-curve window: a formula, or a filter applied to one curve.</summary>
public sealed partial class ComputedCurveViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private bool _nameTouched;
    private bool _unitTouched;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFormula), nameof(IsFilter), nameof(HasParameter), nameof(HasZeroPhase), nameof(ParameterLabel), nameof(KindHelp))]
    private string _kind = ComputedCurveConfig.Formula;

    [ObservableProperty]
    private string _name = "";

    [ObservableProperty]
    private string _unit = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormulaCheck))]
    private string _expression = "";

    [ObservableProperty]
    private ChannelItemViewModel? _source;

    [ObservableProperty]
    private string _parameterText = "";

    [ObservableProperty]
    private bool _zeroPhase = true;

    /// <summary>What the filters are computed against: "time", "rows" or "column" (<see cref="VariableCurve"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVariableTime), nameof(IsVariableColumn), nameof(ParameterLabel), nameof(KindHelp))]
    private string _variableKind = "time";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ParameterLabel), nameof(KindHelp))]
    private ChannelItemViewModel? _variableCurve;

    /// <summary>Unit of the time variable: "ms", "s", "min", "h" or "d".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ParameterLabel), nameof(KindHelp))]
    private string _timeUnit = "s";

    [ObservableProperty]
    private string? _error;

    /// <summary>Computed only between two X values (<see cref="RangeFromText"/>, <see cref="RangeToText"/>).</summary>
    [ObservableProperty]
    private bool _hasRange;

    [ObservableProperty]
    private string _rangeFromText = "";

    [ObservableProperty]
    private string _rangeToText = "";

    public ComputedCurveViewModel(MainViewModel main, ComputedCurveRequest request)
    {
        _main = main;
        Editing = request.Editing;
        // The file it is computed on: that of the edited or clicked curve, else the opened file; only its curves are offered.
        File = request.Editing?.Definition is { } d0 ? main.SourceOf(d0) : request.Source?.Source ?? main.PrimarySource!;
        Curves = main.Channels.Where(c => c != request.Editing && (c.Source ?? main.PrimarySource) == File).ToList();
        // A formula may also read the curves of the other files, brought onto the time of this one.
        InsertCurves = main.HasSeveralFiles
            ? Curves.Concat(main.Channels.Where(c => c != request.Editing && !Curves.Contains(c))).ToList()
            : Curves;

        if (request.Editing?.Definition is { } def)
        {
            _kind = def.Kind;
            _name = def.Name;
            _unit = def.Unit;
            _expression = def.Expression ?? "";
            _source = def.Source is { } s ? main.FindCurve(s, File) : null;
            _parameterText = def.Parameter is { } p ? p.ToString("G6", CultureInfo.CurrentCulture) : "";
            _zeroPhase = def.ZeroPhase;
            _timeUnit = def.TimeUnit ?? "s";
            if (def.Variable == ComputedCurveConfig.VariableRows || def.Variable is null && !HasTimeBase)
                _variableKind = "rows";
            else if (def.Variable is { Length: > 0 } variable)
            {
                _variableKind = "column";
                _variableCurve = main.FindCurve(variable, File);
            }
            _nameTouched = _unitTouched = true;
            if (def.FromRow is { } from && def.ToRow is { } to && main.SelectedXAxis is { } axis
                && File.XValues(axis) is { Length: > 0 } xs)
            {
                _hasRange = true;
                _rangeFromText = Number(xs[Math.Clamp(from, 0, xs.Length - 1)]);
                _rangeToText = Number(xs[Math.Clamp(to - 1, 0, xs.Length - 1)]);
            }
        }
        else
        {
            if (!HasTimeBase)
                _variableKind = "rows";
            _source = request.Source ?? main.PlottedChannels.FirstOrDefault() ?? Curves.FirstOrDefault();
            if (request.Source is not null)
                _kind = ComputedCurveConfig.MovingAverage;
            _parameterText = DefaultParameter(_kind);
            SuggestNameAndUnit();
        }
        if (!_hasRange)
        {
            // Ready to tick: X1–X2 when the measurements are on, else the view.
            if (main.IsMeasuring && main.MeasureA is { } a && main.MeasureB is { } b)
                (_rangeFromText, _rangeToText) = (Number(Math.Min(a, b)), Number(Math.Max(a, b)));
            else if (main.PlotView?.XRange is { } x)
                (_rangeFromText, _rangeToText) = (Number(x.Min), Number(x.Max));
        }
    }

    private static string Number(double value) => value.ToString("G10", CultureInfo.CurrentCulture);

    /// <summary>The cursors X1 and X2 are shown: their range can be taken.</summary>
    public bool CanUseMeasureRange => _main.IsMeasuring && _main.MeasureA is not null && _main.MeasureB is not null;

    public string RangeHelp => L.F("Valeurs de l'axe X ({0}). Ailleurs la courbe est vide ; une intégrale part de 0 au début de la plage, un filtre ne voit que ses points.",
        _main.SelectedXAxis?.Label ?? "");

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void UseMeasureRange()
    {
        if (_main.MeasureA is { } a && _main.MeasureB is { } b)
        {
            RangeFromText = Number(Math.Min(a, b));
            RangeToText = Number(Math.Max(a, b));
            HasRange = true;
        }
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void UseViewRange()
    {
        if (_main.PlotView?.XRange is { } x)
        {
            RangeFromText = Number(x.Min);
            RangeToText = Number(x.Max);
            HasRange = true;
        }
    }

    private static bool TryNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
        || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    /// <summary>The rows of the range (end excluded), or false with <see cref="Error"/> set.</summary>
    private bool TryRangeRows(out int from, out int to)
    {
        from = to = 0;
        if (!TryNumber(RangeFromText, out double x1) || !TryNumber(RangeToText, out double x2))
        {
            Error = L.T("Plage de calcul : entrez deux nombres.");
            return false;
        }
        var rows = _main.RowsInXRange(Math.Min(x1, x2), Math.Max(x1, x2), File);
        int first = -1, last = -1;
        if (rows.Filter is not { } filter)
            (first, last) = rows.End > rows.Start ? (rows.Start, rows.End - 1) : (-1, -1);
        else
        {
            for (int i = rows.Start; i < rows.End; i++)
            {
                if (filter(i))
                {
                    if (first < 0)
                        first = i;
                    last = i;
                }
            }
        }
        if (first < 0)
        {
            Error = L.T("Plage de calcul : aucun point de ce fichier entre ces deux valeurs.");
            return false;
        }
        (from, to) = (first, last + 1);
        return true;
    }

    public ChannelItemViewModel? Editing { get; }

    /// <summary>The file whose columns and rows it uses.</summary>
    public DataSource File { get; }

    private bool HasTimeBase => MainViewModel.HasTimeBaseFor(File);

    public string Title => (Editing is null ? L.T("Nouvelle courbe calculée") : L.T("Modifier la courbe calculée"))
        + (_main.HasSeveralFiles ? " — " + File.Name : "");

    public string OkText => Editing is null ? L.T("Créer") : L.T("Enregistrer");

    public IReadOnlyList<ChannelItemViewModel> Curves { get; }

    /// <summary>The curves the formula can insert: those of its file, then those of the other files.</summary>
    public IReadOnlyList<ChannelItemViewModel> InsertCurves { get; }

    public bool HasOtherFiles => _main.HasSeveralFiles;

    /// <summary>The text inserted for a curve: "[column]", or "[column — file]" for another file.</summary>
    public string ReferenceOf(ChannelItemViewModel item) => _main.ReferenceFrom(item, File);

    public static IReadOnlyList<StyleChoice<string>> KindChoices { get; } =
    [
        new(ComputedCurveConfig.Formula, "Formule"),
        new(ComputedCurveConfig.MovingAverage, "Moyenne glissante"),
        new(ComputedCurveConfig.LowPass, "Filtre passe-bas"),
        new(ComputedCurveConfig.HighPass, "Filtre passe-haut"),
        new(ComputedCurveConfig.Derivative, "Dérivée"),
        new(ComputedCurveConfig.Integral, "Intégrale"),
    ];

    public bool IsFormula => Kind == ComputedCurveConfig.Formula;

    public bool IsFilter => !IsFormula;

    public bool HasParameter => Kind is ComputedCurveConfig.MovingAverage or ComputedCurveConfig.LowPass or ComputedCurveConfig.HighPass;

    public bool HasZeroPhase => Kind is ComputedCurveConfig.LowPass or ComputedCurveConfig.HighPass;

    /// <summary>"Par rapport à": the time (only with a time column), the row number, or another curve.</summary>
    public IReadOnlyList<StyleChoice<string>> VariableChoices => HasTimeBase
        ? [new("time", "Temps"), new("rows", "N° de ligne"), new("column", "Une autre courbe")]
        : [new("rows", "N° de ligne"), new("column", "Une autre courbe")];

    public static IReadOnlyList<StyleChoice<string>> TimeUnitChoices { get; } =
    [
        new("ms", "millisecondes"),
        new("s", "secondes"),
        new("min", "minutes"),
        new("h", "heures"),
        new("d", "jours"),
    ];

    public bool IsVariableTime => VariableKind == "time";

    public bool IsVariableColumn => VariableKind == "column";

    /// <summary>Unit symbol of the variable for the units of the result ("" for rows or a curve without unit).</summary>
    private string VariableSymbol => VariableKind switch
    {
        "time" => TimeUnit == "d" ? L.T("j") : TimeUnit,
        "column" => VariableCurve?.Unit ?? "",
        _ => "",
    };

    /// <summary>The variable in a sentence: "s", "min", "lignes", the unit or the name of the curve.</summary>
    private string VariableText => VariableKind switch
    {
        "time" => VariableSymbol,
        "column" => VariableSymbol.Length > 0 ? VariableSymbol : VariableCurve?.Name ?? "?",
        _ => L.T("lignes"),
    };

    /// <summary>What <c>t</c> is in a formula, with its unit: the time column, or the row number without one.</summary>
    public string TimeHelp => HasTimeBase && File.Dataset.Time?.Channel is { } time
        ? (time.Unit.Length > 0 ? L.F(" = temps, en {0}", time.Unit) : L.T(" = temps"))
        : L.T(" = n° de ligne (pas de colonne de temps)");

    public string ParameterLabel => Kind == ComputedCurveConfig.MovingAverage
        ? L.F("Largeur de la fenêtre ({0})", VariableText)
        : VariableKind switch
        {
            "time" when TimeUnit == "s" => L.T("Fréquence de coupure (Hz)"),
            "rows" => L.T("Fréquence de coupure (cycles par ligne)"),
            _ => L.F("Fréquence de coupure (cycles par {0})", VariableText),
        };

    public string KindHelp => Kind switch
    {
        ComputedCurveConfig.MovingAverage => L.T("Moyenne des points dans une fenêtre centrée sur chaque point : lisse le bruit sans décaler la courbe."),
        ComputedCurveConfig.LowPass => L.T("Garde les variations lentes, enlève celles plus rapides que la fréquence de coupure (filtre RC du 1er ordre)."),
        ComputedCurveConfig.HighPass => L.T("Garde les variations rapides : la courbe moins sa version filtrée passe-bas (enlève la valeur moyenne et la dérive)."),
        ComputedCurveConfig.Derivative => L.F("Pente de la courbe, par {0}.", VariableText),
        ComputedCurveConfig.Integral => L.F("Aire sous la courbe depuis le début du fichier (méthode des trapèzes, en unité × {0}).", VariableText),
        _ => "",
    };

    /// <summary>Live check of the formula: an error, or the curves it uses.</summary>
    public string FormulaCheck
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Expression))
                return "";
            try
            {
                var f = Formula.Parse(Expression);
                var unknown = f.Variables.Where(v => _main.ResolveCurve(v, File) is null && v is not ("t" or "T")).ToList();
                if (unknown.Count > 0)
                    return L.T("Courbe inconnue : ") + string.Join(", ", unknown.Select(u => $"« {u} »"));
                return f.Variables.Count == 0 ? L.T("Formule correcte (constante).") : L.T("Formule correcte. Courbes : ") + string.Join(", ", f.Variables);
            }
            catch (FormulaException ex)
            {
                return L.F("{0} (position {1})", ex.Message, ex.Position + 1);
            }
        }
    }

    /// <summary>Puts "[name]" of a curve into the formula (the window inserts it at the caret).</summary>
    public static string Reference(ChannelItemViewModel item) => $"[{item.Channel.SourceName}]";

    partial void OnKindChanged(string value)
    {
        // "From this curve" then Formule: the formula starts with the curve chosen.
        if (value == ComputedCurveConfig.Formula && string.IsNullOrWhiteSpace(Expression) && Source is not null)
            Expression = Reference(Source);
        ParameterText = DefaultParameter(value);
        SuggestNameAndUnit();
    }

    partial void OnSourceChanged(ChannelItemViewModel? value) => SuggestNameAndUnit();

    partial void OnVariableKindChanged(string value) => SuggestNameAndUnit();

    partial void OnVariableCurveChanged(ChannelItemViewModel? value) => SuggestNameAndUnit();

    partial void OnTimeUnitChanged(string value) => SuggestNameAndUnit();

    partial void OnNameChanged(string value) => _nameTouched = true;

    partial void OnUnitChanged(string value) => _unitTouched = true;

    private string DefaultParameter(string kind) => kind switch
    {
        ComputedCurveConfig.MovingAverage => HasTimeBase ? "1" : "10",
        // In the user's number format: "0,05" could not be read back on an English Windows.
        ComputedCurveConfig.LowPass or ComputedCurveConfig.HighPass => HasTimeBase ? "1" : 0.05.ToString(CultureInfo.CurrentCulture),
        _ => "",
    };

    /// <summary>Suggests a name and unit until the user types their own.</summary>
    private void SuggestNameAndUnit()
    {
        string source = Source?.Name ?? "";
        string unit = Source?.Unit ?? "";
        string t = VariableSymbol;
        string d = VariableKind == "column" && VariableCurve is { } x ? $"d({x.Name})" : "dt";
        (string name, string u) = Kind switch
        {
            ComputedCurveConfig.MovingAverage => (L.F("{0} moyenne", source), unit),
            ComputedCurveConfig.LowPass => (L.F("{0} passe-bas", source), unit),
            ComputedCurveConfig.HighPass => (L.F("{0} passe-haut", source), unit),
            ComputedCurveConfig.Derivative => ($"d({source})/{d}", unit.Length > 0 && t.Length > 0 ? $"{unit}/{t}" : unit),
            ComputedCurveConfig.Integral => ($"∫ {source}", unit.Length > 0 && t.Length > 0 ? $"{unit}·{t}" : unit),
            _ => (L.T("Calcul"), ""),
        };
        if (!_nameTouched || string.IsNullOrWhiteSpace(Name))
        {
            SetProperty(ref _name, UniqueName(name), nameof(Name));
            _nameTouched = false;
        }
        if (!_unitTouched)
        {
            SetProperty(ref _unit, u, nameof(Unit));
            _unitTouched = false;
        }
    }

    private string UniqueName(string name)
    {
        string candidate = name;
        for (int i = 2; _main.Channels.Any(c => c != Editing && (c.Name == candidate || c.Channel.SourceName == candidate)); i++)
            candidate = $"{name} ({i})";
        return candidate;
    }

    /// <summary>The definition, or null with <see cref="Error"/> set.</summary>
    public ComputedCurveConfig? BuildDefinition()
    {
        var def = new ComputedCurveConfig { Kind = Kind, Name = Name.Trim(), Unit = Unit.Trim(), ZeroPhase = ZeroPhase,
            File = File.IsPrimary ? null : File.Index };
        if (HasRange)
        {
            if (!TryRangeRows(out int from, out int to))
                return null;
            (def.FromRow, def.ToRow) = (from, to);
        }
        if (IsFormula)
        {
            def.Expression = Expression.Trim();
        }
        else
        {
            if (Source is null)
            {
                Error = L.T("Choisissez la courbe à traiter.");
                return null;
            }
            def.Source = Source.Channel.SourceName;
            if (VariableKind == "column")
            {
                if (VariableCurve is null)
                {
                    Error = L.T("Choisissez la courbe qui sert de variable.");
                    return null;
                }
                def.Variable = VariableCurve.Channel.SourceName;
            }
            else if (VariableKind == "rows")
                def.Variable = ComputedCurveConfig.VariableRows;
            else if (TimeUnit != "s")
                def.TimeUnit = TimeUnit;
            if (HasParameter)
            {
                if (!double.TryParse(ParameterText, NumberStyles.Float, CultureInfo.CurrentCulture, out double p)
                    && !double.TryParse(ParameterText, NumberStyles.Float, CultureInfo.InvariantCulture, out p) || !(p > 0))
                {
                    Error = L.F("{0} : entrez un nombre positif.", ParameterLabel);
                    return null;
                }
                def.Parameter = p;
            }
        }
        Error = null;
        return def;
    }
}
