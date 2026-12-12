using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using CleanDeck.Services;

namespace CleanDeck;

/// <summary>One line of a list (a program, Store app, startup item or backup); each page binds the columns it shows.</summary>
internal sealed class Row : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>The program, app, startup item, service, kind of junk or backup the row shows (replaced after a change).</summary>
    public required object Item { get; set; }
    public required string Name { get; init; }
    /// <summary>A quiet second line under the name.</summary>
    public string Note { get; init; } = "";
    public Visibility NoteVisibility => Note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    private string _where = "";
    public string Where { get => _where; set { _where = value; Changed(); } }
    public string Command { get; init; } = "";
    private string _status = "";
    public string Status { get => _status; set { _status = value; Changed(); } }
    public DateTime? Date { get; init; }
    public string DateText => Text.Date(Date);
    public string Glyph { get; init; } = G.Program;
    public bool CanTick { get; init; } = true;
    /// <summary>Shown greyed (a Store app Windows won't remove, an undone backup).</summary>
    public double Opacity => CanTick ? 1 : 0.55;

    private long _size;
    public long Size { get => _size; set { _size = value; Changed(); Changed(nameof(SizeText)); } }
    public string SizeText => _size > 0 ? Text.Size(_size) : "";

    private ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set { _icon = value; Changed(); Changed(nameof(GlyphVisibility)); } }
    public Visibility GlyphVisibility => _icon is null ? Visibility.Visible : Visibility.Collapsed;

    private bool _ticked;
    public bool Ticked
    {
        get => _ticked;
        set
        {
            if (_ticked == value || value && !CanTick) return;
            _ticked = value;
            Changed();
            TickChanged?.Invoke();
        }
    }
    public Action? TickChanged { get; set; }

    private bool _on;
    /// <summary>A startup item's switch: <see cref="Switch"/> decides whether the change went through.</summary>
    public bool On
    {
        get => _on;
        set
        {
            if (_on == value) return;
            if (Switch is not null && !Switch(this, value)) { Changed(); return; }
            _on = value;
            Changed();
        }
    }
    public Func<Row, bool, bool>? Switch { get; set; }

    /// <summary>Sets the switch without asking (when the list is filled).</summary>
    public void SetOn(bool on) => _on = on;

    /// <summary>Its id in "new since last time" (kind|id), and its name key (notes, updates).</summary>
    public string SeenId { get; init; } = "";
    public string NameKey { get; init; } = "";

    private bool _isNew;
    /// <summary>First seen after CleanDeck was last opened.</summary>
    public bool IsNew { get => _isNew; set { _isNew = value; Changed(); Changed(nameof(NewVisibility)); } }
    public Visibility NewVisibility => _isNew ? Visibility.Visible : Visibility.Collapsed;

    private string _userNote = "";
    /// <summary>The user's own note ("needed for FL Studio").</summary>
    public string UserNote { get => _userNote; set { _userNote = value; Changed(); Changed(nameof(UserNoteVisibility)); } }
    public Visibility UserNoteVisibility => _userNote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    private string _hint = "";
    /// <summary>A third line of advice (several versions installed), shown when that view is on.</summary>
    public string Hint { get => _hint; set { _hint = value; Changed(); Changed(nameof(HintVisibility)); } }
    public Visibility HintVisibility => _hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Its place among other versions of the same program (null = the only version).</summary>
    public VersionInfo? Versions { get; set; }

    public InstalledProgram? Program => Item as InstalledProgram;
    public ServiceItem? Service => Item as ServiceItem;
    public JunkFound? Junk => Item as JunkFound;
    public StartupItem? StartupItem => Item as StartupItem;
    public BackupRecord? Backup => Item as BackupRecord;

    public override string ToString() => Name;
}
