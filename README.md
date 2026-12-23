# SaReGaMidi

SaReGaMidi is a Windows desktop project for bringing printed Bhatkhande notation into a DAW as separate melody, theka, chords and bass MIDI tracks. Mixcraft is the first DAW targeted.

Import scans, generate an offline draft, and review the editable Devanagari score alongside the source before exporting MIDI.

![SaReGaMidi’s transcription workspace with the composition scan beside the editable Devanagari score](docs/images/saregamidi-transcription.png)

[Download the Windows x64 alpha](https://github.com/sandeepksharma15/SaReGaMidi/releases) for the self-contained ZIP, checksum and release notes.

## Run SaReGaMidi

On Windows with the .NET 11 SDK and Git LFS installed, run these commands from the repository root.

```powershell
git lfs install --local
git lfs pull
dotnet build SaReGaMidi.slnx
dotnet run --project src/SaReGaMidi.UI
```

## Composition studio

SaReGaMidi opens to the **Workspace** page by default. Import pages, import a recording, or resume a recent composition from there. The sidebar takes you between the current source, analysis, score, and generated files as each becomes available. To resume automatically, choose **Reopen previous workspace** under **Settings → At startup**.

New imports use `Srgm-yymmdd-001`, `Srgm-yymmdd-002`, and so on in the configured work folder. Each item in **Recent workspaces** has its own **Resume score** and **Delete** actions. Delete asks you to confirm before permanently removing that folder, including its imported copies and exports.

### Run the development fixtures

On Windows, run `dotnet run --project src/SaReGaMidi.UI -- --studio-demo` to exercise the Studio with generated notation pages and audition audio. The fixture mode saves example scores and MIDI under `.studio-demo` in the configured work folder.

- **Scans**: select a page, change its reading order or rotate it, then build the example OCR draft and open the shared score editor.
- **Recording**: choose Mixed or Solo, start processing, and try Pause, Resume or Cancel and Retry. The mixed route unlocks the four stem auditions. Solo bypasses separation.
- **Review and export**: set the two BPMs, choose Sa and the lead, then build the composition. In the editor, save score changes and select **Generate MIDI**. Use **Back to studio** to view and open the output in Artifacts. Resume a saved demo score after restarting.

The demo uses example analysis data. Its generated audio, notation and transport follow the two chosen tempos. The regular studio routes use the same editor with real recordings and scans.

## Import a recording

Choose **Import recording** and select a local audio file. In **Prepare the recording**, use **Play**, **Pause**, and **Stop** to hear the original. Click the waveform or use the seek slider to move the playhead. Choose **Mixed recording** or **Solo or isolated lead**, then select **Start processing**. The intake shows the recording format, model availability, and available disk space. Mixed imports support up to 10 minutes and solo imports up to 30 minutes.

The processing desk gives you separate checkpoints for **Import & preparation**, **Source separation**, **Tempo & rhythm**, **Sa & melody**, and **Musical review**. In preparation, select **Check recording** to see decoded peak levels, near full-scale samples, channel imbalance, DC offset, and possible 50 or 60 Hz hum. If you hear a problem, select **Remove DC offset** or a narrow hum filter and choose **Preview cleanup**. Switch between **Before** and **After** at the same playhead. Check **Use cleanup for processing** before confirming if you want the cleaned version used by separation and analysis. Applied cleanup is saved alongside the original recording, and both are available in score playback.

The separation step shows the waveform and playback controls for Vocals, Drums, Bass, and Other instruments as their WAV files finish. Play several stems together on the shared timeline, or try selective tabla recovery and compare percussion and accompaniment before deciding whether to apply it. Choose **Vocals**, **Other instruments**, or **Original recording** as the melody lead before approving analysis. Solo recordings skip separation. You can pause separation at a window boundary or cancel and retry the current step using the completed files from this session.

In **Tempo & rhythm**, select **Detect tempo and rhythm** to see source-time ranges and estimated tempi. Play or seek the recording, and use **Split at playhead** to mark a missed change. Choose **Metered**, **Uncertain**, or **Free time** for a section, enter the BPM when metered, and select **Apply section timing**. **Review taal or meter** opens the section rhythm review, where you can use the playhead to place the first sam or downbeat. **Confirm timing** passes this grid to melody and accompaniment analysis.

After analyzing **Sa & melody**, choose **Review melody phrase** to loop the selected lead. Use **Previous**, **Next**, or a range in source seconds to find a phrase. The pitch trace and written swara bars share the playhead. Select a written swara to correct or clear its kan swar or choose a contiguous later swara as its meend destination. **Apply to score** keeps the edits in the draft. The same reviewer opens from a saved recording score, where a notation selection sets the initial range and **Save score** keeps the changes.

In the phrase reviewer, switch between **Recording**, **A · Before cleanup**, and **B · After cleanup** at the same playhead. The preview aims for four principal swaras per maatra. Choose another limit for this phrase or select **No limit**. The reviewer lists any maatras that still exceed the limit so you can decide which attacks to keep. **Keep cleanup** stages the change. **Restore phrase** recovers the prior version while that range is open.

In **Musical review**, **Analyze lead** updates the pitch contour and suggested Sa without rerunning separation. Select the note, octave, and cent offset, and use **Hear Sa** for a comparison tone. **Check bass and drone** previews a sustained Sa or Pa component when the bass stem supplies enough evidence. You can audition **Moving bass** and **Drone** independently and clear the split option to keep the original bass.

The draft opens in the same notation editor used by scanned scores. In **Playback**, use **Source** to hear the original or a selected stem, **Score** to hear the notation, or **Together** to hear them overlaid. The seek slider and highlighted notation share the source clock. Shift-click maatras to select a phrase, use **Go to selection** to seek there, or choose **Notation selection** and enable **Loop playback range** to repeat it. **Score offset (ms)** adjusts the overlay for the Windows MIDI device’s latency. Suggested meend, kan swar, and simple khatka patterns are editable. Possible andolan, gamak and vibrato appear as review cues when a sustained pitch oscillation is detected. Review the inferred Sa and its tuning in **Analysis**. **Use as recording Sa** changes swara names while preserving MIDI pitches and source timing. A cent offset tunes the reference tone. Use **Transpose score** for a separate MIDI playback transposition. **Replace melody from lead** in a saved score reuses local audio and keeps a backup of the previous notation in `revisions`. **Analyze and save bass split** also works in existing mixed workspaces with a saved bass stem.

The app looks for sustained local pulses, saves timing anchors around detected changes, and flags passages without firm evidence as uncertain. Select a maatra and choose **Edit timing at selection** to add a source-time anchor at its start or at a subdivision, mark the region free, metered, or uncertain, and set an entry beat for sam or a pickup. Save the score to keep those corrections.

In Musical Review or the score editor, choose **Review section rhythm** to audition or loop a section using the drum stem or original recording. Review the Indian taal and Western meter suggestions separately. Accept a suggestion, choose a catalog taal, enter a Western time signature, or mark the section unknown. You can correct the pulses per written maatra and place sam or the downbeat with the playhead. Suggestions require recurring percussive evidence and are left unconfirmed until you apply a choice.

MIDI uses the confirmed section signatures and preserves the selected passage’s source duration using tempo events between anchors, including free and uncertain passages. Mixed-recording MIDI has separate Melody, Drums, Other Instruments and Bass tracks. A confirmed drone split adds a Drone track. Bass and Other Instruments follow the detected dominant pitch in their respective stems, and drum transients map to General MIDI kick, snare or hi-hat. Review the results against the separated audio. Other may contain several instruments or an unidentified mixture. The raw stem is always available for audition. When Other supplies the lead, its detected line plays on Melody. Solo and previously saved melody-only imports export the melody track. Automatic lyric transcription is outside this workflow. Scanned-score MIDI retains its separate melody, theka, chords and bass tracks. **Export PDF** saves the current rendered notation for either source.

Windows ZIPs produced by the offline alpha release workflow include all four models. Extract the full ZIP and keep its `Models/` folder beside `SaReGaMidi.UI.exe`.

### Prepare the local stem models for a source build

Git LFS downloads the four HT-Demucs models from this repository to `src/SaReGaMidi.UI/Models/`. The build places them beside the application. After syncing in Visual Studio, run `git lfs pull` in the repository if the models have not yet been downloaded, then rebuild. The first download is approximately 1.2 GiB. Mixed-recording import runs offline after that.

## Import composition pages

1. Choose **Import pages** and select the notation scans. Use **Add pages** for another batch.
2. Review the page order and rotate or remove pages as needed. Set the title and taal.
3. Select **Build OCR draft** to save the scans and the draft together. If recognition needs manual work, use **Open for manual entry** to save the pages and open the editor. The original files stay in their original locations.

Each import gets its own work folder with numbered scans in `source`, a `composition.json` page manifest, and an `artifacts` folder for later output. Choose **Open work folder** from the **Score** screen to see the saved files.

Use **Settings** to choose Light or Dark and set the work folder for future imports. By default, imports go under `%LOCALAPPDATA%\SaReGaMidi\Work`. Existing composition folders stay where they were created.

The studio can reopen an existing composition from **Recent workspaces** or by browsing to a folder containing `composition.json`. **Generate MIDI** and **Export PDF** save new entries under **Artifacts**. Each entry keeps the exported file, its exact score snapshot, the source manifest, and the export settings. An entry shows whether its revision matches the current saved score, including when the export used unsaved edits. Older files remain available as untracked exports. Open an export, reveal it in Explorer, or open its score snapshot from the history.

## Transcribe a composition

From **Score**, select **Open score editor**. The **Notation** tab shows Devanagari swaras above the lyrics with vibhaag marks. Select a maatra to edit it using the swara palette and live preview. Select a swara to add khatka, kan swar or meend to the next swara. The grouping curve applies to the whole maatra. Use **S Lyric continuation** to insert an extender in the lyric row. Set the first maatra of each section's **Start beat** relative to sam. The **Details** tab is available for table editing.

For the three original Ranjish Hi Sahi scans in reading order, **Load Ranjish Hi Sahi draft** brings in the printed sthayi and antara as a draft. Review the notes and cues against the book. **Save score** stores the transcription as `score.json` in the workspace. Open the score editor again to resume editing.

### Generate a draft from scans

Draft generation runs offline inside SaReGaMidi using [TesseractOCR 5.5.4](https://www.nuget.org/packages/TesseractOCR/5.5.4) by Charles Weld and Kees van Spelde. Build and publish include the native libraries and the [Hindi model from tessdata_fast](https://github.com/tesseract-ocr/tessdata_fast/blob/main/hin.traineddata). Windows requires the matching [Microsoft Visual C++ Redistributable](https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist). Clear any existing `SAREGAMIDI_TESSERACT` user environment variable and restart the app to use the bundled engine.

For a manual scan workspace, open the score editor, choose the taal, and select **Generate draft**. The draft opens beside the original scans. The prototype reads layouts with visible vibhaag dividers and equal-length divisions, such as Dadra. Review the flagged layout, swaras, lyrics, and any missing pages before selecting **Save score**. Complex ornaments, unequal subdivisions, and repeat paths require musical review.

### Test recognition

Set `SAREGAMIDI_REFERENCE_SCANS` to a local folder containing the three original Ranjish Hi Sahi scans. The scans stay outside the repository. Run `dotnet run --project tests/SaReGaMidi.Recognition.Tests -- -showLiveOutput` to check the detected rows, line lengths, pickups, and repeat blanks against the existing transcription. Set `SAREGAMIDI_RUN_OCR_BENCHMARK=1` to include exact timed-swara and lyric comparisons.

For an EXE comparison, rerun the benchmark with `SAREGAMIDI_TESSERACT` set to the full path of a Tesseract 5 executable. Both paths use the bundled Hindi model, the same PNG crops, and single-line segmentation.

## Development

- [Composition studio mockups](docs/design/composition-studio.html) · [UX walkthrough](docs/design/WORKFLOW.md)

- [Development plan](docs/development/DEVELOPMENT_PLAN.md)
- [Coding style](docs/development/CODING_STYLE.md)
- [Project memory](docs/development/PROJECT_MEMORY.md)

### Publish an offline Windows alpha

In **Actions → Windows alpha release → Run workflow**, select `main` and enter a new tag such as `v0.1.0-alpha.3`. The release checkout includes the four Git LFS models from SaReGaMidi. The workflow checks their SHA-256 digests before building and again inside the ZIP.

The release workflow verifies the extracted package on Windows with outbound traffic blocked for the app. Run the same check against a downloaded release and review its report. [Offline Windows verification](docs/development/OFFLINE_WINDOWS.md)
