# SaReGaMidi project memory

## Product decisions

- Accept printed Hindustani compositions in Bhatkhande notation. Keep an internal composition representation usable for on-screen notation, printing, and MIDI export.
- Export melody, theka, chords and bass as separate MIDI tracks on channels 1, 10, 2 and 3 respectively. Bass plays the harmonic root at each harmonised vibhaag, adding the perfect fifth of the chord on the last maatra of non-khali divisions lasting at least three maatras. Khali uses a softer held root. Mixcraft is the first DAW targeted.
- Derive the accompaniment from a standard tabla theka for the composition's taal. Keep the bol pattern independent of the playback instrument so it can also drive a Western drum kit.

## Implementation decisions

- Group UI sources by feature in Workspace, Transcription, Notation, Recognition, Midi, and Settings. Keep XAML with its code-behind, keep transcription partials together, and retain the shared SaReGaMidi.UI namespace.

- The desktop app is `src/SaReGaMidi.UI`, a C# WPF application targeting .NET 11. Both import paths converge on the composition editor. Studio demo supplies the fixture-driven flow. The normal studio routes connect existing offline engines to the same source, processing, review, score, and artifact screens. The active backlog is in DEVELOPMENT_PLAN.md.
- Keep the composition representation independent of WPF and MIDI so each output can use the same musical data.
- `src/SaReGaMidi.Music` adapts swara and tonic-relative pitch calculations from Clefer.Domain and Devanagari pitch symbols from Clefer.Lipi. Komal underlines, tivra strokes and saptak dots are separate from the glyph text. [Notation reference](https://www.indianmusic.in/downloads/d5694c6845bb4439abb25138180f939f_Hindustani_Music_ThBook1_Eng.pdf)
- The built-in taal catalog adapts six Clefer.Domain patterns and adds Sooltal, Ektal, Chautal and Tilwada with their own Devanagari thekas. Each entry covers one maatra and a null entry represents a rest. Rupak starts on both sam and khali and uses the 0–1–2 marking convention. Instrument mapping and stroke timing belong in playback. [Taal reference](https://naadabrahma.in/taal) · [Additional thekas](https://musicsheets.site/taals)
- Clefer's rendering layout, audio analysis models and AI-backed raag lookup remain reference material. Define composition timing and the interpretation of printed sustain and rest signs before reusing score-level code.

- Imports record user-confirmed page order in a versioned manifest beside copied scans. Each new composition has its own workspace with source and artifact folders. The work-folder setting applies to future imports.

- The versioned score file stores composition, sections, and maatras. Each section starts on an explicit beat of the taal. Swara durations are exact maatra fractions. Lyric text and review annotations are stored separately from swara events. Source page references are independent of cycle timing. Khatka, kan swar and outgoing meend attach to pitched swaras. Maatra grouping is a display mark, and S extends the lyric syllable without changing musical time.

- In the printed Sthayi of Ranjish Hi Sahi, the second pass borrows Dadra beats 1–3 from the upper row, then uses the lower row from beat 4. Borrowed swaras resolve through explicit written-maatra references while the written swara cells remain blank. Printed-line starts affect layout only.
- Transcription shows the written score. Performance pass ranges remain in the saved score for playback. Swaras within a maatra use tighter spacing and can shrink to fit the beat column.
- Transcription Details shows the calculated beat within the taal and uses the same Devanagari glyphs as Notation. Edit Maatra owns the source page, explicit start beat, and grouping controls.
- Prototype assisted transcription before MIDI export. Recognition runs locally using page geometry and Tesseract with the Hindi model. Use the ordered scans to generate an editable written draft, validate it with the score model, and surface uncertain readings for review. Keep repeat and return instructions as review cues until performance order can be confirmed in the app. Use local copies of the reference scans for regression tests without distributing them in the repository.
- Use printed ink geometry alongside OCR for notation-specific marks. Propose a meend only where an arc connects adjacent cells with readable pitches. Reserve visible review markers in the notation for unreadable swaras and keep other review cues in tooltips and Details.
- Detect printed lyric continuation signs by shape and preserve their count and position around the syllable. Use Hindi OCR to read the syllable and keep the OCR fallback for ambiguous shapes.
- Compare full-cell OCR with tighter crops for weak readings. Keep printed silence, lyric nukta, swara octave dots, and tivra strokes grounded in the scan geometry.
- Run Tesseract through the TesseractOCR NuGet package by default and ship the benchmarked Hindi model with the app. Keep the explicit executable override for comparisons using the same model, crops, segmentation, and word confidence aggregation.
- Explicit meend endpoints use stable swara anchors, following Clefer's span model. A span can cross multiple maatras and printed lines. Older next-swara meends remain readable.
- The meend editor can filter destinations by written maatra distance. A fully blank maatra keeps its rhythm position and may still borrow swaras during a pass. The score exposes each written S as a LyricalContinuation marker on the lyric line.

- Preserve an S printed as a swara sustain. It holds the preceding pitch for its written duration. An S in the lyric row independently continues the vowel.

- Automatically save successful OCR drafts in the workspace score. Transcribe reopens the saved score. Regeneration replaces it after confirmation and successful recognition. Manual edits use Save score.

The MIDI proof uses Type 1 files, one quarter note per maatra, 960 ticks per quarter, and one bar per taal cycle. An opening pickup keeps its beat offset from sam. The export dialog offers written order and saved passages. Melody uses the principal pitches and sustains. Theka uses a separate General MIDI drum mapping on channel 10. Meend uses a linear melody-channel pitch bend through contiguous written swaras, with the destination articulated on its written beat. A rest or the end of a passage interrupts a link. A kan swar sounds softly on the written onset and takes one eighth of the written subdivision before any sustain. Both attacks highlight the same printed glyph group. A bracketed khatka divides its written time equally among the principal, next higher scale swara, next lower scale swara and principal again. Play and Export take neighbours from the full composition using the current Analysis cutoff. An outgoing meend starts on the returning principal. Manual verification in Mixcraft is pending.

In-app playback auditions the exported MIDI through the Windows default MIDI output. Play and Export share passage, tonic and tempo for the open transcription. Live Melody, Theka, Chords and Bass switches affect the audition only. A selected phrase starts immediately at its written taal beat and can loop. The theka fills the Sthayi-to-Antara gap, or plays one extra cycle when the two melodies meet without a gap. Chords start on vibhaag boundaries using the frequent scale and the first principal attack in the division. Playback and export offer melody-rooted harmony or smoother voice leading.

The optional Show chords overlay in Notation uses the same vibhaag harmony plan as MIDI. The chord dialog previews a single division with all four tracks. Applying or restoring harmony saves the current score. A manual voicing belongs to its written starting maatra and stores its root and pitches relative to Sa, so reopening and transposition preserve the choice. Automatic harmony continues to follow the analysis cutoff and harmony mode.

During audition, highlight the sounding melody swara in the written notation using MIDI event timing. Borrowed maatras highlight the source glyph, and a sustain keeps the preceding glyph highlighted until its note ends.

Record agreed decisions and recurring constraints here. Keep task progress in the relevant work item or conversation.

Scale analysis counts principal note attacks in written order, pooling saptaks and counting kan separately. Notes strictly below the adjustable cutoff (default 5%) are rare. The analysis tonic defaults to C♯4.


Recording and scan imports converge at the same score file and notation editor. Recording imports use Windows Media Foundation and the local SaNiDhaPa HT-Demucs specialists for mixed recordings. A source page of 0 denotes recording provenance. Keep scan workspaces readable and preserve their generated accompaniment. Recorded melody uses a neutral notation grid with local tempo regions adapted from Clefer when the source supplies enough steady pulse. Persist the measured BPM per section and keep a fixed-tempo fallback for weak pulse evidence and older scores. MIDI playback and export use the same tempo events. Clefer-style pitch-contour analysis suggests ornament review cues alongside editable meend, kan swar and khatka. PDF export uses the existing Devanagari notation visuals for both sources.

Mixed recordings preserve separate vocal, drums, bass and other audio files. Save accompaniment events on the maatra containing their onset so MIDI export uses the same written passage and section tempo map as the melody. Bass and Other Instruments export dominant pitches, and the drum track maps transients to General MIDI percussion. Scan exports keep their generated accompaniment.

Windows alpha releases are dispatched from main with a new alpha tag. The release checkout fetches the four HT-Demucs models from SaReGaMidi’s own Git LFS storage. It verifies SHA-256 before building and again from the release ZIP. The packaged models make mixed-recording import work offline on first launch.

The fixture studio is entered explicitly and stores its workspaces in `.studio-demo` below the configured work folder. It generates its own notation pages and synthesized audio. Both demo routes use the existing editor and score persistence, and Generate MIDI writes uniquely named artifacts into the workspace. Keep the supplied real recordings and scanned pages as development fixtures. The synthesized demo source and stems follow the fixture score’s timing regions.

The recording wizard has explicit preparation, separation, and musical analysis checkpoints before review. Preparation snapshots the source in the studio job folder. The separation models receive 44.1 kHz stereo, and the musical analysis uses mono at its own sample rate. Publish each completed stem by rename after its WAV is closed. Retry within the open studio session reuses prepared audio and complete stem files. The musician can audition the stems and choose the initial melody lead before analysis. A reviewed recording is committed to a saved workspace only after its source, stems and score are in place. Ordered scan OCR commits with the scanned source manifest. Back up saved and pending score revisions before replacing an OCR draft.

Source Separation auditions the local Demucs stems on a shared sample timeline. Optional tabla recovery transfers likely attacks from Bass and Other into Drums while preserving their summed audio. The A/B selector switches audition sources at the same playhead. A separate opt-in uses the recovered stems for analysis and for the saved recording workspace.

Import & Preparation checks decoded peaks, channel balance, DC offset and possible mains hum. Before/after auditions share a 44.1 kHz sample timeline and preserve mono or stereo. DC correction and a narrow 50 or 60 Hz notch are opt-in, with no trimming or level normalization. A confirmed prepared WAV feeds separation and analysis and is saved beside the unmodified source. Later lead analysis reuses that prepared WAV where available.

Recording source-time anchors are optional score data keyed to written maatras and fractions. Original and stem playback drive the transport from the local audio device position. Score-only playback uses the same source coordinates. Preserve source durations in recording MIDI using tempo events between anchors. Retain existing scan and older recording score formats.

Lead changes reuse the original or completed local stems and quantize onto the saved recording time map. Sa and its cents offset define the reference tone. Relabelling preserves MIDI pitches, and transposition is explicit. Drone detection is optional and conservative. Keep the raw bass alongside derived moving-bass and drone files, and write their distinct MIDI roles using the existing source timing.

Recording rhythm choices and accent evidence belong to individual sections. Ranking remains separate for taal and Western meter. An accepted pulse ratio and downbeat change the musical grid over the existing source-time anchors. MIDI signature and tempo events preserve playback time across these changes. Unknown and free-time sections carry explicit labels, and scan taal and accompaniment remain separate.

The Tempo & Rhythm checkpoint builds a timing-only draft before tracking pitch. The prepared mix supplies tempo evidence and the active Drums stem supplies rhythm evidence when available. BPM edits rebuild the selected grid within its existing source-time bounds. Splitting at the playhead adds a boundary without moving the surrounding sections. Confirmed timing, taal and meter carry through Sa and melody analysis, notation and MIDI.

Recording phrase review uses the same source-time map for local lead playback, the pitch contour and sustained written swaras. Meend corrections use stable note anchors within a continuous passage, and kan corrections attach to the principal swara. Applying the review updates the written events while preserving their timing and the recorded pitch evidence. The reviewer is shared by the Sa & Melody checkpoint and saved recording scores.

The live composition Studio is the main WPF window. It opens to Workspace by default. The startup dropdown can restore the previous real workspace to its Score screen. A settings file with only the legacy startup flag uses the Workspace default and retains its remembered path. About is an in-window page, and `--studio-demo` starts the isolated fixture mode for development. Settings apply the work folder to future imports without moving the open workspace. Both import paths commit new workspaces as `Srgm-yymmdd-001` and up using the local date, with existing folders left readable. Each recent workspace owns its Resume and Delete actions. Delete requires confirmation and removes the named folder and its contents. The recording intake streams audio into a fixed-size local waveform and previews it with play, pause, stop, and seek before processing.

New exports commit the artifact, content-derived score revision, score snapshot, source manifest, and export settings as one directory. The current saved score determines the revision status. Release publication is gated on the offline check of the exact extracted Windows ZIP.

The Windows qualification workflow can also run both full recordings and both scan sets from `data` against the extracted package. The scans use printed page order. Real-fixture checks cover full stem durations, reopened workspaces, the editor's PDF renderer, MIDI track routing and source-time alignment, and revision history. Mixcraft audition remains a separate Windows listening check.
