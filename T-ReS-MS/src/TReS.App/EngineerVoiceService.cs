using System;
using System.Collections.Generic;

namespace TReS.App;

/// <summary>
/// Local Windows text-to-speech for the engineer, through SAPI
/// (SAPI.SpVoice COM) with late binding. Chosen over System.Speech because
/// it needs no NuGet package, works fully offline with the voices already
/// installed in Windows, and adds nothing to the self-contained installer.
/// A Spanish voice (es-ES/es-*) is selected when installed; otherwise the
/// Windows default voice is used and <see cref="HasSpanishVoice"/> says so
/// for the settings panel. Speaking purges any pending phrase first, so
/// the queue can never accumulate stale announcements.
/// </summary>
public sealed class EngineerVoiceService : IDisposable
{
    // SpeechVoiceSpeakFlags: SVSFlagsAsync | SVSFPurgeBeforeSpeak.
    private const int SpeakAsyncPurge = 1 | 2;

    private dynamic? _voice;
    private bool _disposed;

    public bool IsAvailable { get; private set; }
    public bool HasSpanishVoice { get; private set; }
    public string? SelectedVoiceName { get; private set; }
    public string? Error { get; private set; }

    public EngineerVoiceService(int rate, int volume)
    {
        try
        {
            var type = Type.GetTypeFromProgID("SAPI.SpVoice");
            if (type is null)
            {
                Error = "SAPI no está disponible en este Windows.";
                return;
            }

            _voice = Activator.CreateInstance(type);
            if (_voice is null)
            {
                Error = "No se pudo crear la voz SAPI.";
                return;
            }

            SelectSpanishVoice();
            _voice.Rate = Math.Clamp(rate, -10, 10);
            _voice.Volume = Math.Clamp(volume, 0, 100);
            IsAvailable = true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            _voice = null;
            IsAvailable = false;
        }
    }

    private void SelectSpanishVoice()
    {
        try
        {
            dynamic voices = _voice!.GetVoices();
            var count = (int)voices.Count;
            dynamic? spanish = null;
            string? spanishName = null;
            for (var index = 0; index < count; index++)
            {
                dynamic candidate = voices.Item(index);
                var description = (string)candidate.GetDescription();
                string? language = null;
                try
                {
                    language = (string)candidate.GetAttribute("Language");
                }
                catch
                {
                    // Some voices expose no Language attribute; the
                    // description check below still applies.
                }

                // SAPI language ids are hex LCIDs: 0C0A = es-ES, 080A =
                // es-MX, etc. Any 0x..0A primary language is Spanish.
                var isSpanish = IsSpanishLanguageId(language) ||
                                description.Contains("Spanish", StringComparison.OrdinalIgnoreCase) ||
                                description.Contains("Español", StringComparison.OrdinalIgnoreCase) ||
                                description.Contains("Castellano", StringComparison.OrdinalIgnoreCase);
                if (!isSpanish)
                    continue;
                // Prefer es-ES (0C0A) over other Spanish variants.
                if (spanish is null ||
                    string.Equals(language, "C0A", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(language, "0C0A", StringComparison.OrdinalIgnoreCase))
                {
                    spanish = candidate;
                    spanishName = description;
                }
            }

            if (spanish is not null)
            {
                _voice.Voice = spanish;
                HasSpanishVoice = true;
                SelectedVoiceName = spanishName;
            }
            else
            {
                dynamic current = _voice.Voice;
                SelectedVoiceName = (string)current.GetDescription();
            }
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }

    private static bool IsSpanishLanguageId(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
            return false;
        // GetAttribute("Language") may return several space-separated ids.
        foreach (var part in language.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(part, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var lcid) &&
                (lcid & 0x3FF) == 0x0A)
                return true;
        }

        return false;
    }

    public void SetRateAndVolume(int rate, int volume)
    {
        if (_voice is null || _disposed)
            return;
        try
        {
            _voice.Rate = Math.Clamp(rate, -10, 10);
            _voice.Volume = Math.Clamp(volume, 0, 100);
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }

    /// <summary>Speaks one phrase, replacing anything still pending.</summary>
    public void Speak(string text)
    {
        if (_voice is null || _disposed || string.IsNullOrWhiteSpace(text))
            return;
        try
        {
            _voice.Speak(text, SpeakAsyncPurge);
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }

    public void Stop()
    {
        if (_voice is null || _disposed)
            return;
        try
        {
            // Empty phrase with purge silences current speech.
            _voice.Speak(string.Empty, SpeakAsyncPurge);
        }
        catch
        {
            // Nothing to silence.
        }
    }

    public IReadOnlyList<string> InstalledVoiceNames()
    {
        var names = new List<string>();
        if (_voice is null)
            return names;
        try
        {
            dynamic voices = _voice.GetVoices();
            for (var index = 0; index < (int)voices.Count; index++)
                names.Add((string)voices.Item(index).GetDescription());
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }

        return names;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
        if (_voice is not null && System.Runtime.InteropServices.Marshal.IsComObject(_voice))
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(_voice);
        _voice = null;
        IsAvailable = false;
    }
}
