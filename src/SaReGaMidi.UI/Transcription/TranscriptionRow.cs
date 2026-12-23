using System.Collections.Generic;
using System.ComponentModel;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

public sealed class TranscriptionRow : INotifyPropertyChanged
{
    private string _beat = string.Empty;

    public int SourcePage { get; set; }

    public string Section { get; set; } = string.Empty;

    public int? StartBeat { get; set; }

    internal double? RecordingBpm { get; set; }

    internal RecordingTimingKind? RecordingTiming { get; set; }

    internal IReadOnlyList<RecordingAnchor>? RecordingAnchors { get; set; }

    internal IReadOnlyList<RecordingStemNote>? StemNotes { get; set; }

    public string Beat
    {
        get => _beat;
        internal set
        {
            if (_beat == value)
                return;

            _beat = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Beat)));
        }
    }

    public string Swaras { get; set; } = string.Empty;

    public string Lyrics { get; set; } = string.Empty;

    public bool ShowGrouping { get; set; }

    public bool? StartsPrintedLine { get; set; }

    public bool IsBlank { get; set; }

    internal TranscriptionRow? BorrowedFrom { get; set; }

    internal ChordChoice? Chord { get; set; }

    public string Annotation { get; set; } = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;
}
