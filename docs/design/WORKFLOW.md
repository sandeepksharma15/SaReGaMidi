# Composition studio interaction design

Open [composition-studio.html](composition-studio.html) locally in a desktop browser. The single file uses system fonts, deterministic drawings and synthesized audition tones. No network or installation is required. Its score fragment, source traces, findings and artifact entries are examples. Import actions open example data, and Generate simulates a saved artifact.

## Walkthroughs

[Workspace](workspace.png) · [Scan intake](scan.png) · [Processing desk](process.png) · [Musical review](review.png) · [Composition editor](editor.png)

**Scan.** Choose Scanned notation. Swap the two pages, build the OCR draft, and open the shared editor. Compare the page and the written phrase, move to the next maatra, then generate MIDI. The scan route offers score playback. Original and Together become relevant when an audio recording is attached.

**Track.** Choose Recorded track, select Mixed recording or Solo, and start processing. Advance the sample job with the primary button. Select a stage to inspect its evidence. When separation completes, audition the stems. Pause/resume or cancel. Review the region map and Sa, select a lead and a rhythm interpretation, then build the composition. Switch the editor transport between Score, Original and Together. Generate MIDI and follow the saved entry back to the score. The sidebar also supports direct inspection of the example screens.

## Interaction contract for WPF

| Screen | Primary decision | Recovery and detail |
| --- | --- | --- |
| Workspace | Start with ordered pages or a recording, or resume a composition | Recent items show source type, last edited revision and missing source status |
| Scan intake | Verify page sequence, rotation and legibility | Review crop and taal if needed. Reuse an existing draft. Preserve user corrections before regenerating |
| Track intake | Confirm source and choose mixed or isolated processing | Show duration, channels, free space, decode support and offline model availability. Preserve dynamics in the original. Apply resampling, optional denoising and level changes only to a derived working copy |
| Processing desk | Follow the current stage and audition completed stems | Completed, running, queued, skipped, failed and cancelled states use text. Show elapsed time and counts when known. Allow inspection of earlier results while later stages run. Retry only affected stages |
| Musical review | Confirm temporal regions, lead source, rhythm and tonic | Loop the evidence interval for each candidate. Permit manual time anchors and unknown labels. Changing an upstream decision identifies affected results before recomputation |
| Shared editor | Correct a phrase in context, then listen | Keep source beside the same beat. Preserve present edit-maatra tabs, analysis, chord audition and print support. Next/previous review cue, keyboard shortcuts and undo belong here |
| Generate / artifacts | Generate, see the saved file and return to the composition | Record relative path, source revision, export settings and generation time. Use unique output names. Show retry on disk failure and reveal/open on success |

### Evidence shown at each recording stage

1. **Preparation** — duration, channel/level and clipping indicators; audition original versus prepared audio.
2. **Separation** — progress by stem/window; vocals, drums, bass and other. Enable each stem when its file is complete. Bypass for isolated input.
3. **Signal overview** — waveform, spectrogram and source-time ruler using a shared selection.
4. **Rhythmic features** — onset strength and percussive accents. Contrast a straight pulse with subdivisions.
5. **Tempo and meter** — editable segments with BPM, grouping and uncertainty. Free-time audio keeps its duration without a fictitious downbeat.
6. **Tonic** — candidate Sa, octave, tuning offset and comparison tone. Reinterpret recorded notes relative to an accepted tonic.
7. **Pitch** — continuous contour on an absolute time axis, voiced/unvoiced spans, editable swara and ornament proposals. Retain meend across maatras and distinguish andolan from a run of fresh attacks.
8. **Taal** — sam/khali, vibhaag boundaries and matching percussion evidence. Permit a time signature or unknown when theka evidence is weak. Meter and named taal have separate fields.
9. **Raag** — optional, with phrase examples, direction of motion and important resting notes. A pitch-class set alone is insufficient. Make Skip as easy as accepting a suggestion.
10. **Post-processing** — assemble the score, keep the inferred and corrected layers, list parts and surface unresolved conflicts. Bass movement, tanpura-like drone and a polyphonic accompaniment can coexist. A name in the instrumentation list need not imply a separate stem or a transcribable MIDI part.

### Musical and engineering choices for review

Use source seconds as the stable coordinate for recordings. Store alignment anchors against written maatras and swara events, with a per-performance occurrence for repeated phrases. All three transport modes use the same seek position. Together can mix the source with selected score parts and independent levels. Manual sync offset handles fixed latency; local anchors address tempo drift. Preserve concert pitch when changing the recording reference. For Western repertoire use tonic/key and meter language where appropriate and allow modulation or no confident key.

The proposed unmetered editor keeps the contour in seconds until the first reliable pulse. Before MIDI export, offer time-preserving rendering against an explicit reference tempo or a user-confirmed grid. Keep the free-time label and original source timing in the composition. Current fixed-tempo fallback scores remain readable.

Reuse WPF theme resources, virtualized lists, accessible labels and focus order. Reserve an accent for the next action and a separate accent for audition. Make evidence available through text and values alongside graphs. During development, test 125–200% display scaling and both light and dark themes. The mockup uses a dark workspace and a paper-coloured score to maintain contrast between controls and notation.

### Review script

- From a fresh launch, find both entry paths and resume a score without choosing an analysis model.
- Start a mixed job, pause it, resume, and audition the bass after separation. Repeat with a solo source and confirm the bypass.
- Keep the opening free, change the later BPM, select meter-only, change Sa, and leave raag unassigned.
- Compare score, source and together at the same phrase. On a scan, verify page order, lyric alignment and alternate printed lines.
- Cancel the export dialog, then generate successfully. Identify where the artifact went and return to the score.
