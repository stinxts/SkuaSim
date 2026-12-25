using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkuaSim.Core.Scenarios;

namespace SkuaSim.UI.ViewModels;

/// <summary>One class slot (Solo, Farm, Dodge, Boss) of the CoreBots settings.</summary>
public partial class CboSlotRow : ObservableObject
{
    private readonly Action _changed;

    public CboSlotRow(CboSlot slot, Action changed)
    {
        Slot = slot;
        _changed = changed;
    }

    public CboSlot Slot { get; }
    public string Name => Slot.Name;
    public IReadOnlyList<string> Modes { get; } = ["", "Base", "Atk", "Def", "Farm", "Solo", "Supp", "Dodge", "Ultra"];

    [ObservableProperty] public partial string ClassName { get; set; } = "";
    [ObservableProperty] public partial string Mode { get; set; } = "";

    partial void OnClassNameChanged(string value) => _changed();
    partial void OnModeChanged(string value) => _changed();
}

/// <summary>One CoreBots flag: unchecked and checked are written, the middle state leaves CoreBots' default.</summary>
public partial class CboFlagRow : ObservableObject
{
    private readonly Action _changed;

    public CboFlagRow(string key, string label, Action changed)
    {
        Key = key;
        Label = label;
        _changed = changed;
    }

    public string Key { get; }
    public string Label { get; }

    [ObservableProperty] public partial bool? Value { get; set; }

    partial void OnValueChanged(bool? value) => _changed();
}

/// <summary>"CoreBots settings" section: load a CBO file, the class and mode per slot and the main flags.</summary>
public partial class ScenarioEditorViewModel
{
    // Every CBO value of the scenario, also the keys the section does not show (kept as they are).
    private Dictionary<string, JsonElement> _cbo = new(StringComparer.OrdinalIgnoreCase);
    private bool _cboGiven;

    public ObservableCollection<CboSlotRow> CboSlots { get; } = new();
    public ObservableCollection<CboFlagRow> CboFlags { get; } = new();

    [ObservableProperty] public partial string CboInfo { get; set; } = "";

    private void EnsureCboRows()
    {
        if (CboSlots.Count > 0)
            return;
        foreach (var slot in CboSettings.Slots)
            CboSlots.Add(new CboSlotRow(slot, OnCboEdited));
        foreach (var (key, label) in new[]
                 {
                     ("DisableBestGear", "Disable best gear"), ("DisableAutoEnhance", "Disable auto enhance"), ("RestCheck", "Rest"),
                     ("PrivateRooms", "Private rooms"), ("PublicDifficult", "Public for difficult"), ("BankMiscAC", "Bank misc AC items"),
                     ("MessageBoxCheck", "No message boxes"), ("AntiLag", "Anti lag")
                 })
            CboFlags.Add(new CboFlagRow(key, label, OnCboEdited));
    }

    private void LoadCbo(Dictionary<string, JsonElement>? cbo, bool fromFile)
    {
        EnsureCboRows();
        _cbo = new Dictionary<string, JsonElement>(cbo ?? [], StringComparer.OrdinalIgnoreCase);
        _cboGiven = cbo != null;
        var dirtyBefore = _suppressDirty;
        _suppressDirty = true;
        try
        {
            foreach (var row in CboSlots)
            {
                row.ClassName = CboText(row.Slot.ClassKey);
                row.Mode = CboText(row.Slot.ModeKey);
            }
            foreach (var flag in CboFlags)
                flag.Value = CboText(flag.Key) is { Length: > 0 } text ? string.Equals(text, "True", StringComparison.OrdinalIgnoreCase) : null;
        }
        finally
        {
            _suppressDirty = dirtyBefore;
        }
        UpdateCboInfo(fromFile);
    }

    private string CboText(string key) => _cbo.TryGetValue(key, out var v)
        ? v.ValueKind switch { JsonValueKind.String => v.GetString() ?? "", JsonValueKind.True => "True", JsonValueKind.False => "False", _ => v.ToString() }
        : "";

    private void UpdateCboInfo(bool fromFile)
    {
        var file = !string.IsNullOrWhiteSpace(_baseScenario.CboFile) ? " The scenario's cboFile is read too; these values win over it." : "";
        CboInfo = (_cboGiven || _cbo.Count > 0
            ? $"{_cbo.Count} CoreBots value(s){(fromFile ? " loaded from the file (values only, the file is not kept)" : "")}."
            : "No CoreBots settings: scripts run with CoreBots' defaults.") + file;
    }

    private void OnCboEdited()
    {
        if (_suppressDirty)
            return;
        WriteCboRows();
        UpdateCboInfo(fromFile: false);
        MarkDirty();
    }

    // A value is written only where the section shows one or a key already exists: an untouched scenario stays without "cbo".
    private void WriteCboRows()
    {
        foreach (var row in CboSlots)
        {
            SetCboText(row.Slot.ClassKey, row.ClassName.Trim());
            SetCboText(row.Slot.ModeKey, row.Mode);
        }
        foreach (var flag in CboFlags)
        {
            if (flag.Value is { } on)
                _cbo[flag.Key] = CboSettings.ToElement(on ? "True" : "False");
            else
                _cbo.Remove(flag.Key);
        }
    }

    private void SetCboText(string key, string value)
    {
        if (value.Length > 0 || _cbo.ContainsKey(key))
            _cbo[key] = CboSettings.ToElement(value);
    }

    private Dictionary<string, JsonElement>? BuildCbo() =>
        _cbo.Count > 0 || _cboGiven ? new Dictionary<string, JsonElement>(_cbo, StringComparer.OrdinalIgnoreCase) : null;

    [RelayCommand]
    private async Task LoadCboAsync()
    {
        if (_dialogService == null)
            return;
        var path = await _dialogService.PickOpenFileAsync("Load CoreBots settings (CBO_Storage)", null,
            new[] { ("CBO file", new[] { "*.txt" }), ("All Files", new[] { "*.*" }) });
        if (string.IsNullOrWhiteSpace(path))
            return;
        var problems = new List<string>();
        var values = CboSettings.ParseFile(path, problems);
        if (problems.Count > 0)
        {
            CboInfo = string.Join(" ", problems);
            return;
        }
        // The values replace the scenario's: the path is not kept, since CBO file names hold the account name.
        _baseScenario.CboFile = null;
        LoadCbo(values, fromFile: true);
        MarkDirty("Loaded CoreBots settings (unsaved)");
    }

    [RelayCommand]
    private void ClearCbo()
    {
        _baseScenario.CboFile = null;
        LoadCbo(null, fromFile: false);
        MarkDirty("Cleared CoreBots settings (unsaved)");
    }
}
