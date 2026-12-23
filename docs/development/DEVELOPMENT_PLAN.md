# SaReGaMidi development plan

## Product milestone

A musician brings a recording or ordered notation scans into one offline Windows workspace, corrects a proposed composition, rehearses it, and exports an editable MIDI file for Mixcraft. The first development milestone is the **complete navigable WPF workflow with fixture data**. Implement the processing stages behind it in subsequent milestones.

[Open the interactive design](../design/composition-studio.html) · [Screen behaviour and musical decisions](../design/WORKFLOW.md)

## Baseline reviewed

GitHub main at `c316e78`. The implementation already has two entry paths. The earlier scan-first milestones have become regression coverage.

| Area | Working implementation | Gap for this milestone |
| --- | --- | --- |
| Scans | Ordered pages, bundled Hindi OCR, saved drafts, source review, glyph and lyric editing | Show import, recognition and recovery states within one workspace |
| Audio | Media Foundation decode, solo or mixed import, four local ONNX HT-Demucs specialists, persisted stems, original/stem audition | Replace the yes/no separation prompt with an explicit source choice, stage progress and early audition |
| Musical analysis | Principal pitch, relative Sa, local pulse/tempo estimates, drum events, dominant bass/other pitches and ornament cues | Free-time regions, editable anchors, meter/taal candidates, bass versus drone, source roles and optional raag evidence |
| Editor and playback | Both sources feed the score editor. MIDI highlights notes. Recording Sa can be relabelled. Source audio can play separately. | One transport with Score, Original and synchronised Together modes. Resolve timing across pickups, repeats and free time |
| Outputs | Scan melody/theka/chords/bass, solo melody, mixed melody/drums/other/bass. MIDI and notation PDF export exist | Workspace artifact history, provenance, stale-output indication and export destination feedback |
| Distribution | Windows WPF on .NET 11, NuGet OCR with Hindi model and four ONNX models in Git LFS. Offline alpha workflow verifies model digests | Exercise first launch and all paths with the network disabled. Surface missing model, disk, duration and decoder limits before processing |

## Ordered backlog

| Priority and milestone | Deliverable | Exit check |
| --- | --- | --- |
| P0 · 1. UI vertical slice | Build home, ordered scans, recording setup, processing desk, musical review, shared editor and artifact list. Add the minimal Generate MIDI dialog. Use deterministic fixtures and an explicit demo mode. Start with existing WPF controls and shared theme resources. | A new user completes both routes by keyboard. Recordings allow solo bypass, cancel/retry, stem audition and Sa review. Scans go directly from OCR to the editor. Test restarts, dark/light contrast, scaling and narrow windows. |
| P0 · 2. Connect existing engines | Route current importers, OCR, ONNX separation, score editing, MIDI and PDF through the new screens. Report real units of work, cache completed stages, keep source files immutable and manual edits recoverable. | Reopen both existing example workspaces. A failed stem can be retried. Cancel leaves no partial file labelled complete. Verify on a network-disabled machine with bundled models. |
| P0 · 3. Timing and listening | Persist a source-time map per region with free, metered and uncertain states. Support beat/maatra anchors, sam/downbeat correction and pickup entry. Drive score, source, overlay, loops and seeks from a shared transport. | An unmetered intro followed by two tempi stays aligned at each reviewed anchor and after seek/loop. Measure drift against source timestamps. Provide an explicit export policy for free-time passages. |
| P1 · 4. Lead, Sa and parts | Audition each stem. Let the musician pick vocal or instrumental lead. Estimate tonic with octave and fine tuning, separate sustained drone from moving bass, and expose pitch contours and uncertain instrumentation. | Relabelling Sa preserves source pitch and timing. Tonic transposition is a distinct playback action. Retain glides and octave marks through save/reopen. Allow multiple or unidentified instruments in Other. |
| P1 · 5. Rhythm and optional raag | Rank Indian taal and Western meter independently by region. Fit accents, grouping and plausible cycle phase. Offer meter-only, unknown and manual entries. Add an opt-in raag candidate view once phrase-level evaluation supports it. | Dadra and a Western six-pulse example can yield different conclusions. Test khali, asymmetric cycles, layakari, tempo doubling and absent percussion. Raag suggestions show supporting phrases and an abstain option. |
| P1 · 6. Export and release qualification | Revision-aware MIDI/PDF artifact entries, reopen/reveal files, final Mixcraft audition, offline packaging and performance checks. | Compare actual MIDI notes, parts, tempi and alignment to the reviewed composition. Confirm manual chords, bass, drum continuity, meend and lyric continuation on scan fixtures. Publish the supported operating envelope. |

## P0.1 implementation and verification

On Windows, run `dotnet run --project src/SaReGaMidi.UI -- --studio-demo` to run the two fixture routes. It saves demo scores separately from normal workspaces. The portable checks cover page order, processing pause and retry, solo bypass, chosen Sa, tempo changes, and MIDI tracks for both routes. The supplied MP3s and scans are regression inputs for decoding and OCR. The score and source audition in Together use fixture timing.

Use the review script in [the workflow design](../design/WORKFLOW.md) on Windows to check keyboard navigation, restart and resume, both themes, and display scaling before signing off the UI exit check. P0.2 connects the real processing engines to the studio screens.

## P0.2 engine connection

The normal studio routes use the current offline Media Foundation decoder, HT-Demucs separation, transcription, Hindi OCR, and shared editor. Recording retries within an open studio session keep prepared data and finished stem WAVs. Scan OCR and the source manifest commit together. The editor saves previous score revisions before regenerating OCR. The Artifacts view opens the actual MIDI and PDF outputs.

Native Windows acceptance covers both supplied scan sets, mixed and isolated recordings, cancellation and retry, older workspace reopening, and export with network access disabled. Source-time anchors, synchronized real-audio playback, and finer timing edits belong to P0.3.

## P0.3 timing and listening

Recording scores keep their local timing anchors beside the editable maatras. Source seconds drive playback, and the editor maps them back to the current maatra and swara. The source selector switches between the original and saved stems. Use Score, Source or Together with the same seek position, and loop the whole recording, a notation selection or a saved passage. The Together offset compensates for fixed audio-device latency. New imports flag uncertain pulse regions for review. Set a free, metered or uncertain region in **Edit timing at selection** and use the entry beat to correct sam or start on a pickup. Older recordings derive an initial map from their saved tempos and decoded length.

Recording MIDI preserves elapsed source time between anchors. Free and uncertain passages use tempo events for this purpose while the score retains its region labels. Scans use their existing notation and export path.

The portable regression fixture measures mapped MIDI against known source timestamps through an unmetered intro, pickup and two tempi. It also covers sub-maatra anchors, a partial last maatra, seeking back into a sustained note and replaying a saved range. Windows acceptance should play the original and drums from the same position, switch stems during playback, loop across a tempo boundary, and confirm Together alignment with the output device after a seek. Repeat with networking disabled.

## P1.4 lead, Sa and parts

Review the original, vocals, drums, bass and Other locally. A change of lead transcribes the selected local waveform onto the existing source-time map. Other supplies its dominant pitch and remains an auditionable audio mixture. Saved score lead changes preserve the tempo, anchors, lyrics and other parts, and back up the previous melody before replacement.

The raw pitch contour retains its original source timestamps. Suggested Sa includes an octave and a median cent offset from sustained pitches. The comparison tone uses the chosen fine tuning. Relabelling Sa preserves concert MIDI pitches and ornaments. Playback transposition is a separate operation.

Drone detection looks for a persistent low Sa or Pa component in the separated bass waveform. It keeps the raw bass, exposes separately auditionable moving bass and drone when supported, and adds a dedicated MIDI channel. Review can abstain or keep the original bass. Existing mixed workspaces can save a split from the Analysis tab. Previous saved score revisions retain their audio files. The detector can confuse a long stable bass note with drone, and it does not identify the acoustic instrument. Native Windows acceptance includes choosing, auditioning and switching parts with the network disabled.

## P1.5 section rhythm review

The offline analyzer ranks catalog taals and Western meters independently from local percussion attacks. Use **Review section rhythm** during Musical Review or in an existing recording score. Audition the original or drums for a section and review the fit, pulse ratio and first sam/downbeat. Accept a suggestion, select another catalog taal, enter a Western time signature, or mark the section unknown. Confirmed choices are saved per section alongside the source-time map. The analyzer abstains when the available attacks are weak, uniform or insufficiently repetitive. Its taal evidence comes from grouping and bass-versus-upper attacks, so its rankings remain suggestions for review.

Confirmed choices update cycle labels in the notation and time-signature events in MIDI. MIDI converts its tick grid and compensates with tempo events, preserving source timestamps when changing the time signature, pulse ratio or pickup. Free and unknown sections use a technical MIDI grid with explanatory markers. Scanned scores retain their existing taal and accompaniment behavior. Optional raag suggestions remain deferred until phrase-level evaluation supports them.

## P1.6 export history and Windows qualification

MIDI and PDF exports publish their file, exact versioned score snapshot, source manifest, and settings together. The history compares the captured score revision with the current saved score. Unsaved edits can be exported and identified, and older flat exports remain visible. Open or reveal an export and open its score snapshot from **Artifacts**.

The self-contained ZIP is checked for x64 runtime files, Hindi OCR data, native dependencies, and all four pinned models. A native smoke check runs against the extracted executable with outbound traffic blocked and reports timings and peak working set. The release gate uses the same check. Mixcraft listening and long-recording performance remain separate acceptance checks. [Offline Windows verification](OFFLINE_WINDOWS.md)

## Recording workflow · Tempo and rhythm checkpoint

Tempo detection and rhythm review now precede Sa and melody analysis. Use the waveform to split a missed boundary, set a BPM or mark free or uncertain timing, and use the existing rhythm review to place sam or the downbeat. Section edits keep the surrounding source-time anchors fixed. The benchmark covers a free opening, separate metered sections, persisted cycle choices, and MIDI alignment across a reviewed tempo change.

## Recording workflow · Sa and melody phrase review

Review loops the analyzed lead against its source-time pitch contour and written swaras. Apply or clear meend and kan swar in the draft or in a reopened recording score. Verification covers the bounded loop, the audio-driven cursor, stable meend destinations, and the saved grace-note and pitch-bend MIDI events.

## How to choose an analysis engine

Keep the current pipeline as the control. Freeze a labelled evaluation set before tuning. Include solo vocal, solo instrument, drone without bass, mixed tabla/vocal, long alap into bandish, tempo change, swing or compound meter, and non-Indian pop/rock/country. Hold out performers and compositions. Use short rights-cleared excerpts with source-time annotations. Keep development scans and user recordings out of distributed test data unless redistribution is authorised.

Compare local candidates on the same hardware and excerpts. Report pitch accuracy in cents and octave mistakes, tonic and octave separately, beat and sam timing error, cycle-phase errors, region boundary error, and false pulse detections during free time. For ornaments compare contours and endpoints by ear. For stems record lead leakage, lost attacks, listening preference, runtime and peak memory. Measure instrument/taal/raag precision at the confidence threshold actually shown, including how often the system abstains. Track musician correction time per recorded minute as the end-to-end measure.

Agree quantitative release thresholds after measuring the baseline and annotator disagreement. Evaluate CPU-only first and make optional acceleration fail back gracefully. Adopt a new model or package only after checking redistribution terms, offline availability, installed size and a measurable improvement on held-out recordings. No model download or paid API should be necessary while a track is processing.
