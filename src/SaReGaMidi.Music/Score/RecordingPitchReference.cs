using System;
using System.Linq;

namespace SaReGaMidi.Music.Score;

public static class RecordingPitchReference
{
    public static CompositionScore ChangeSa(CompositionScore score, int sa)
    {
        if (score.RecordingSa is not int previous || previous == sa)
            return score;

        return score with
        {
            RecordingSa = sa,
            Sections = score.Sections.Select(section => section with
            {
                Maatras = section.Maatras.Select(maatra => maatra with
                {
                    Swaras = maatra.Swaras.Select(note => Relabel(note, previous, sa)).ToArray()
                }).ToArray()
            }).ToArray()
        };
    }

    public static SwaraEvent Relabel(SwaraEvent note, int previous, int sa)
        => note with { Pitch = Rebase(note.Pitch, previous, sa), KanSwara = Rebase(note.KanSwara, previous, sa) };

    private static SwaraPitch? Rebase(SwaraPitch? pitch, int previous, int sa)
    {
        if (pitch is not SwaraPitch note)
            return null;

        int offset = PitchConverter.GetMidiNote(note, previous) - sa + 12;
        if (offset is < 0 or > 35)
            throw new ArgumentException("That Sa puts a swara outside the editor’s three octaves.");
        return new SwaraPitch((Swara)(offset % 12), (Saptak)(offset / 12 - 1));
    }
}
