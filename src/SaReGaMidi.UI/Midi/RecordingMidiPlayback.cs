using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NAudio.Midi;

namespace SaReGaMidi.UI;

/// <summary>Schedules the score against a caller-supplied recording clock.</summary>
internal sealed class RecordingMidiPlayback
{
    private readonly TimedMessage[] _messages;
    private int _next;

    internal RecordingMidiPlayback(byte[] bytes)
    {
        using MemoryStream stream = new(bytes);
        MidiFile file = new(stream, true);
        List<TimedMessage> messages = [];
        double seconds = 0;
        long previous = 0;
        int microseconds = 500_000;
        foreach (MidiEvent item in file.Events.SelectMany(track => track).OrderBy(item => item.AbsoluteTime))
        {
            seconds += (item.AbsoluteTime - previous) * (double)microseconds / (1_000_000 * file.DeltaTicksPerQuarterNote);
            previous = item.AbsoluteTime;
            if (item is TempoEvent tempo)
                microseconds = tempo.MicrosecondsPerQuarterNote;
            else if (item is NoteEvent or ControlChangeEvent or PitchWheelChangeEvent or PatchChangeEvent)
                messages.Add(new TimedMessage(seconds, item.GetAsShortMessage()));
        }
        _messages = messages.ToArray();
    }

    internal void Seek(double seconds, Action<int> send)
    {
        Dictionary<(int Channel, int Data), int> settings = [];
        Dictionary<(int Channel, int Note), int> sounding = [];
        _next = 0;
        while (_next < _messages.Length && _messages[_next].Seconds < seconds)
        {
            int message = _messages[_next++].Message;
            int command = message & 0xF0;
            int channel = message & 15;
            int data = (message >> 8) & 127;
            if (command is 0x90 or 0x80)
            {
                if (command == 0x90 && (message >> 16) != 0 && channel != 9)
                    sounding[(channel, data)] = message;
                else
                    sounding.Remove((channel, data));
            }
            else if (command == 0xB0)
            {
                // RPN data entries depend on the controller sequence, including deselection.
                send(message);
            }
            else
                settings[(channel, command)] = message;
        }
        foreach (int message in settings.Values)
            send(message);
        foreach (int message in sounding.Values)
            send(message);
    }

    internal void Advance(double seconds, Action<int> send)
    {
        while (_next < _messages.Length && _messages[_next].Seconds <= seconds)
            send(_messages[_next++].Message);
    }

    private readonly record struct TimedMessage(double Seconds, int Message);
}
