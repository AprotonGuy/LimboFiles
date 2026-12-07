# LIMBOFILES — Known Issues & Limitations

Honest list of what does not work (yet). Updated each step.

## Open

| # | Area | Issue | Planned |
|---|---|---|---|
| 3 | Import | Progress counts items, not bytes: one huge file or folder shows no progress until done. | Step G |
| 4 | Import | Dropping images straight from a web browser (not a saved file) isn't supported. | Later |
| 5 | Import | When the PC loses power mid-import, the partial copy is discarded at next start (original untouched) — the user must import again. | By design |
| 6 | Move | Originals on network drives can't go to the Recycle Bin and are deleted after verification (the confirm dialog says so). | By design |
| 10 | Quick menu | The shortcut (Ctrl+Alt+L) works only while LIMBOFILES runs — now in the tray and started with Windows by default. On keyboards where AltGr acts as Ctrl+Alt (e.g. US-International), Ctrl+Alt+L also catches AltGr+L (ø); pick another shortcut in Settings if you type that. The real key press while another app is in front, the tray clicks and drag-out from the small menu were not tested by automation (simulated with the shortcut's Windows message). | Your test |
| 12 | Theme | Windows' own dialogs (file pickers, confirmations) follow Windows' theme, not the LIMBOFILES palette. | Step G (custom dialogs) |
| 16 | Archives | **RAR support is untested**: RAR files can't be created without WinRAR, so no RAR sample exists in the tests. 7Z, ZIP, TAR, TAR.GZ and GZ are tested. | Test with a real RAR file |
| 17 | Archives | Password-protected archives/entries are listed but blocked. | Later |
| 18 | Archives | Previewing or extracting single files from big *solid* 7Z/RAR archives is slow (everything before the file must be decompressed). | By design of the format |
| 19 | Archives | Archives inside archives are listed as files; they are not opened automatically. | By design |
| 20 | Archives | TAR/GZ/BZ2/XZ are recognised by file name ending (.tar, .gz, .tgz …). | — |
| 21 | Archives | SharpCompress's RAR decoder: licence is MIT, but confirm the RAR-decoding provenance before a public release. | Before release |
| 22 | Archives | Row thumbnails inside archives only for ZIPs (and extracted files); 7Z/RAR/TAR would be too slow. PDFs inside archives have no thumbnail (viewer works). | — |
| 15 | Keyboard | Delete-while-typing guard and Space-to-preview are covered in code but were not keyboard-tested by automation (focus was in another app). | Manual test |
| 23 | Viewer | EPS is never rendered (needs Ghostscript, AGPL). AI only when saved "PDF compatible". | By design |
| 24 | Viewer | Password-protected PDFs aren't supported. Animated WebP/APNG show the first frame only. | Later |
| 26 | Viewer | Viewer keyboard shortcuts were tested via buttons; keys themselves need a manual check (automation can't safely type into other windows). | Manual test |
| 27 | Cleanup | Age is measured from the import date (not from when you last used an item). | — |
| 29 | 3D | **FBX is untested with a real file** (none available to generate); three.js' FBX loader handles modern binary FBX best, old/ASCII FBX often fails. | Test with your own FBX |
| 30 | 3D | Models inside archives are read into memory up to 128 MB per file (same limit as previews); larger ones must be extracted first. | Later |
| 31 | 3D | A single model file imported on its own can't see its textures/.mtl (they're separate items). Import the folder or archive instead. | By design (step E Workspace may help) |
| 32 | 3D | Animations are counted but not played. KTX2/Basis textures are not supported. | Later |
| 33 | 3D | Needs the Microsoft Edge WebView2 Runtime (built into Windows 11 and most Windows 10 PCs); without it a clear message is shown. | — |
| 34 | Sessions | Whether an app is still running is only known when Windows gives LIMBOFILES the process. Apps that reuse an already open window (e.g. Windows 11 Notepad tabs, Photoshop, Blender when already open) may show "running" or "closed" inaccurately. Sessions are therefore never closed automatically. | By design |
| 35 | Sessions | Change detection runs while LIMBOFILES is open (and on demand / at start). Edits made while it was closed are found at the next start. | — |
| 36 | Drag-out | Drags now use the Windows shell's own data object (as File Explorer does), checked by a test but not yet with real Illustrator/Photoshop/Blender. Like a drag from Explorer, Illustrator **places** a file dropped onto an open document's canvas and **opens** it when dropped on the empty workspace or the document tab bar. Very large files are copied before the drag starts (wait cursor). | Your test |
| 37 | Start-up | "Start with Windows" (on by default since 0.2.6) writes a per-user Run entry the first time LIMBOFILES runs for your Windows account; test runs never write it, so starting after signing in and the tray's Start with Windows / Exit items need your check. | Your test |
| 38 | Open with | Microsoft Store apps appear only via "Other Windows apps…" (they have no program path LIMBOFILES can start directly), so they can't be remembered as the preferred app. | — |
| 39 | Workspace | Working copies take disk space (status bar and Settings → storage show how much). "Whole archive" copies of big archives take a while. | — |
| 41 | Save | Every saved file is read back and compared (SHA-256). On network folders this doubles the transfer time. | By design |
| 42 | Save | Saved copies keep Windows' download mark (Zone.Identifier) when the original had one, so Windows still warns before opening downloaded programs/documents. | By design |
| 43 | Empty | "Empty LIMBOFILES" removes items and safe working copies; settings, logs and the remembered "Open with" apps stay. | By design |
| 44 | Save | Typing a folder path into the Windows folder picker first opens that folder; press "Select Folder" once more (Windows behaviour). | — |
| 45 | Theme | A theme change needs a restart (Settings offers "Restart now"). Windows' own dialogs and message boxes follow the Windows theme. | — |
| 46 | Installer | Script-based (no .exe/.msi): no installer tool (Inno Setup/WiX) is available here. The app isn't code-signed, so SmartScreen may warn. | Before public release |
| 47 | Installer | Tested on this Windows 11 PC only, into a scratch folder; the Start menu shortcut and Settings → Apps entry were not created here. Windows 10 (2004+) is supported by the build but untested. | Manual test |
| 48 | Settings | Not built from the spec's settings list: thumbnail quality, preview limits, moving the vault/workspace to another drive. | Later |
| 49 | Compare | Compares images (PNG/JPG/WebP/GIF/BMP/TIFF/ICO) only — not SVG, PDF or 3D. Images are decoded up to 8192 px per side. | Later |
| 51 | Favourites | Microsoft Store apps (e.g. Photos) have no program file, so they can't be favourites or named on the Open button ("Opens with Windows' default app" is shown instead). | — |
| 52 | Favourites | Reordering uses up/down arrows, not drag-and-drop. With several items selected, "Open in" is off (one working copy per file). | Later |
| 53 | Drag-out | Illustrator places a file dropped onto an open document (also from Explorer); use "Open in Illustrator" to open an EPS as an editable document. | By design (Illustrator) |
| 54 | Suggestions | Only apps that register with Windows for a file type are suggested, plus Blender for 3D. Programs that only import inside a project (Unreal, Unity) or aren't verified (ZBrush, Marmoset) aren't suggested — use Open with… or drag-out. | Later (on request) |
| 55 | Blender | The Blender import was tested headless; opening Blender with a window from LIMBOFILES needs your check. Older Blender versions (e.g. 4.3) can fail on FBX files made by newer tools — LIMBOFILES always picks your newest Blender. | Your test |
| 56 | Suggestions | The list is read once per file type per session; an app installed while LIMBOFILES runs appears after a restart. | — |
| 57 | Locations | Switching locations restarts LIMBOFILES. Items aren't moved between locations (use Save to folder + import, or Fetch). Network folders can't be storage locations. | By design |
| 61 | Folders | A folder shown via Fetch is read when you open it or press Fetch — it doesn't update by itself while open. Very large trees are capped at 50,000 entries. | — |
| 62 | Folders | Files in such a folder are opened as the real files (like Explorer), so there are no Sessions/change tracking for them; use "Keep a copy" to store one in LIMBOFILES. Save to folder isn't offered there (use Explorer). | By design |
| 63 | Folders | Delete inside a shown folder was tested in code only — the in-app test didn't delete any of your files. Network folders have no Recycle Bin (the dialog warns). | Your test |
| 64 | Library | Only the top level of a shown folder goes into the library categories; files inside its sub-folders are reached by opening the folder tile (and searching inside it). The library re-reads folders on Fetch / when LIMBOFILES comes to the front, not while you look at it. Pin is not available for these files. | — |
| 65 | Look | Zip and folder tiles show a zip/folder icon, not a collage of the photos inside (open the zip to see them). | Later, if wanted |
| 66 | Look | The v0.3.0 light theme was built with the same keys as dark but not checked by eye. | Your test |
| 67 | Look | Very deep folder paths inside a zip are cut off on the right of the toolbar on small windows (Up / Back still work). | Later |
| 68 | Code | Code tiles show a `{ }` icon, not a small picture of the first lines. | Later (stage 2 of the mockup) |
| 69 | Code | HTML is shown as code only; a "page view" (rendered without scripts or internet) is not built yet. | Later (stage 2 of the mockup) |
| 70 | Code | Colouring is a simple per-line approximation (no full parser): unusual constructs, e.g. JavaScript regex literals, template strings over several lines or HTML with embedded `<style>`/`<script>`, may be coloured imperfectly. Line counts include the empty line after a final line break, like most editors. | Accepted |
| 71 | Code | Files over 4 MB get no code preview (open them in an app); the inspector box shows the first 300 lines. The light theme's code colours are not checked by eye. | Accepted / your test |
| 72 | 3D pictures | The hidden 3D render gives up after 45 s per model and Blender after 3 minutes; such files keep their type icon (or the picture saved in the .blend). Use *Make preview* to try Blender again. | — |
| 73 | 3D pictures | Blender renders in Workbench (fast, plain colours, image textures where the material has one) — not your EEVEE/Cycles look. Use the 3D viewer's *Use this view as thumbnail* for GLB/FBX/OBJ…; for .blend this is the only automatic option. | By design |
| 74 | 3D pictures | Background Blender renders were tested with Blender 5.2 only, on .blend files without linked libraries. .blend files are opened with scripts disabled. | Your test |
| 75 | 3D pictures | Video and PSD tiles still show type icons. | Later |
| 76 | 3D | Still not viewable: 3DS, USD, MAX/MA/MB, C4D, SKP (they are 3D Models but only get a type icon; Open sends them to an app). Collada animations are counted, not played. | Later |
| 77 | Folders | A very big folder (a whole drive) lists only its first 50,000 files and folders; deeper folders can be incomplete and search inside it only finds those. Add the sub-folder you need under FOLDERS to see all of it. The library tiles of a drive's top-level folders show sizes counted from at most 10,000 files each. | Later |
| 13 | Dev | Repo on a network share: builds go to `%USERPROFILE%\LIMBOFILES-dev-build`, git needs `safe.directory`. | — |

## Fixed

| Area | Issue | Fixed in |
|---|---|---|
| Thumbnails | (#8) 3D files showed type icons only; now a picture of the model on tiles, also inside zips and folders | v0.3.7 |
| 3D pictures | Blender renders came out almost black (Blender's engine list only reports the current engine, so Workbench was never chosen) — caught in testing, never released | v0.3.7 |
| 3D viewer | (your report) DAE files couldn't be previewed and had no tile picture; PLY the same | v0.3.8 |
| 3D viewer | Lamps inside model files (e.g. Blender's default lamp in a .dae) washed models out to white; Studio light made all colours pale | v0.3.8 |
| Folders | (your report) A whole drive, or a folder containing LIMBOFILES' storage, couldn't be added under FOLDERS ("A whole drive is too big to show") | v0.3.8 |
| Search box | Two clear (×) buttons overlapped | Phase 2 |
| Icon | (#50) The app icon was a placeholder "L"; now your ghost-file logo everywhere (exe, windows, taskbar, tray, shortcuts) | v0.3.2 |
| Preview | Enabled for images that can't be decoded | Phase 2 |
| Accessibility | Icon buttons had no accessible names | Phase 2 |
| Startup | Folders passed on the command line were silently ignored | Step A |
| Startup | Duplicate theme key crashed the app at launch (now covered by a UI smoke test) | Step A |
| Search | Search ignored files inside folders | Step B |
| Archives | An all-zero ".zip" was accepted as an empty archive | Step B |
| Archives | Duplicate names inside an archive were matched in the wrong order (caught by size checks, nothing wrong was written) | Step B |
| Settings | View mode and sort order reset on restart | Step C |
| Theme | Checkboxes/radio buttons used the Windows accent colour instead of the palette | Step C |
| Accessibility | Open-with app list read out as code names to screen readers | Step E |
| Status bar | Long status messages ran into the storage summary | Step F |
| Workspace | Working-copy disk use wasn't shown in Settings → storage | Step F |
| Viewer | No side-by-side image comparison | Step G |
| Selection | Only one item could be selected (Save/Delete per item) | Step G |
| Drag-out | Dragging an EPS from an archive into Illustrator gave a placed picture instead of the vector file (drag offered only a bare file list, copy-only) | After step G |
| Dev | Builds ended up in a hidden folder of the Claude app (AppData\Local is redirected for packaged apps); now in %USERPROFILE%\LIMBOFILES-dev-build | After step G |
| Theme | Transparent images got dark thumbnail boxes in the light theme | After step G |
| Favourites | Favourite buttons were missing after a restart (caught in testing, never released) | After step G |
| Open with | Windows' "Pick an application" window was shown as the default app for types without a default (e.g. .fbx) | After step G |
| Storage | Choosing a folder in Downloads for New location gave no way to just show it; it now asks "show with Fetch" or "use as storage" | v0.2.2 |
