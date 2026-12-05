# LIMBOFILES — Development Progress

Spec: *LIMBO Temporary File Vault & Creative Asset Viewer v1.0* (renamed LIMBOFILES).
Each step is approved by the product owner before the next starts.

| Step | Status | Date |
|---|---|---|
| Phase 1 — Core foundation (vault, SQLite, import copy/move, drag-drop, delete, recovery) | ✅ Approved | 2026-12-04 |
| Phase 2 — Thumbnails, search, sort, grid/list, details preview, Preview window, Open | ✅ Approved | 2026-12-04 |
| Architecture review for spec v1.0 | ✅ Approved | 2026-12-04 |
| Step A — Rebrand + core additions | ✅ Approved | 2026-12-04 |
| Step B — Archives (ZIP/7Z/RAR/TAR/GZ) + contents browser | ✅ Approved | 2026-12-04 |
| Step C — Image + vector viewers, thumbnails, Settings (added by request) | ✅ Approved | 2026-12-04 |
| Step D — 3D viewer (WebView2 + three.js) | ✅ Approved | 2026-12-04 |
| Step E — Open With, Workspace, sessions, drag-out, tray | ✅ Approved | 2026-12-04 |
| Step F — Save / Delete / Empty LIMBOFILES | ✅ Approved | 2026-12-04 |
| **Step G** — Polish: light theme, multi-select, compare, settings, installer | 🔶 Built, awaiting approval | 2026-12-04 |

## Step A — what was built

- **Rename** to LIMBOFILES: window, exe (`LIMBOFILES.exe`), namespaces `LimboFiles.*`,
  storage `%LOCALAPPDATA%\LIMBOFILES` with `Database\`, `Thumbnails\`, `Settings\`, `Logs\`.
- **Official palette** as two-layer design tokens (`Brand.*` → `Limbo.*`) in `Themes/LimboTheme.xaml`.
  One functional colour added for Delete/errors only (`Brand.Danger`).
- **Schema v2** (automatic upgrade): `items.kind`, `items.pinned`, `items.source_path`; `entries` table
  (renamed from `archive_entries`) with per-file SHA-256; SVG/EPS/AI moved to the new **Vectors** category.
- **Read-only originals** in the vault.
- **Folder import** as one item: structure kept, every file hashed, links skipped and reported,
  drive roots and folders containing LIMBOFILES' own storage refused, Move = Recycle Bin after verification.
- **Quick menu (Q)**: pinned + recent items, search, keyboard driven; Pin/Unpin (Ctrl+P).
- Sidebar: "3D Models", "Vectors".

## Step B — what was built

- **SharpCompress 0.50.12** (MIT) reads ZIP, 7Z, RAR, TAR, GZ, TAR.GZ/TGZ, BZ2, XZ. ZIP/7Z/RAR use random access; TAR/GZ-style formats are read front to back; solid 7Z/RAR too.
- **Indexing**: an archive's file list is read once (in the background after import) into the `entries` table — nothing is extracted. Schema v3 adds `items.index_state/index_error` and `entries.source_key`.
- **Security** (`ArchiveEntrySanitizer` + `PathGuard`): Zip Slip / `..`, absolute/UNC/drive paths, `:` streams, reserved device names, trailing dots/spaces, control characters → entry **blocked** (listed with the reason, never written). Link entries blocked; LIMBOFILES never creates links. Password-protected entries blocked. Duplicate / case-colliding / file-vs-folder names get "(2)" suffixes.
- **Archive bombs** (`ArchiveLimits`): entry count cap, compression-ratio check, real bytes counted against the declared size and a per-archive total, free-space check before and during extraction, confirmation above 2 GB.
- **Damaged or disguised archives**: reported clearly ("Unreadable archive" badge + reason), e.g. a `.zip` that is really empty or another format.
- **Extraction** of selected files/folders or everything into `Vault\{id}\extracted\` — structure preserved, read-only, download mark copied, written via `.limbopart` temp files (cleaned up after a crash), progress + Cancel.
- **Preview images straight from an archive** (read into memory, max 128 MB) — no extraction needed.
- **Remove extracted** (archive stays); deleting an archive item removes its extracted files too (the confirmation says so).
- **Contents browser** for archives *and* folder items: breadcrumbs, up, folders first with sizes, search inside, multi-select, Extract selected / all, Preview, Open (real files only), status per file.
- **Search finds files inside** folders and archives (main search and quick menu).

## Step C — what was built

- **Viewer window** (replaces the old Preview): mouse-wheel/+/− zoom around the cursor, drag to pan, Fit (0), Actual size (1), Fullscreen (F11), ←/→ previous/next through the visible list (main list or archive/folder contents), background checkerboard / dark / slate / light (B, remembered). Photos are decoded at screen size first and re-decoded sharper when zoomed in (capped at 64 MP).
- **Animated GIF** playback (WpfAnimatedGif 2.0.2, Apache-2.0).
- **SVG** (SharpVectors 1.8.6, BSD-3) after `SvgSanitizer`: DTD/XXE/entity bombs refused; scripts, foreignObject, event handlers, external `href`/`src`/CSS `url()`/`@import` removed; only `#id` and embedded `data:image/...` kept. Rendered as true vectors (sharp at every zoom). The caption says how many unsafe parts were removed.
- **PDF and PDF-compatible Illustrator (.ai)** through the PDF engine built into Windows (`Windows.Data.Pdf`, app now targets Windows 10 SDK 19041); pages (PgUp/PgDn), re-rendered sharp at the zoom level. **EPS** shows an explanation + Open (Ghostscript is AGPL).
- **Thumbnails** for SVG and PDF/AI (first page); **thumbnails inside the contents browser** for files on disk and for images/SVG inside ZIPs (read straight from the archive).
- Details panel shows "vector, W × H" / "N pages" and a preview for SVG/PDF.
- **Settings page** (sidebar → Settings), saved instantly to `Settings\settings.json` (atomic write, damaged file → defaults + `.bad` copy):
  - Storage location with breakdown (items, extracted, thumbnails, database, logs, free) and *Show in Explorer*.
  - Quick-menu key inside the app (capture box, validation against keys LIMBOFILES needs).
  - **System-wide shortcut** (off by default, e.g. Ctrl+Shift+Space; must include Ctrl/Alt/Win): brings LIMBOFILES forward — also when minimised — with the quick menu open. Reports when Windows/another app already uses the combination.
  - **Automatic cleanup** (off by default): remove items older than N days, never pinned ones; asks first (default) with a list; a "No" isn't repeated until restart; checks at startup and hourly; *Clean up now…*.
  - Drag-and-drop default: copy or move (Shift does the other).
  - View mode, sort order and viewer background are remembered.
- Windows 11 controls (checkboxes, radio buttons, focus lines) now use the brand accent instead of the Windows accent colour.

## Step D — what was built

- **3D viewer window** hosting a local three.js 0.170.0 page (`src/LimboFiles.App/Viewer3D`) in WebView2. Formats: **GLB, glTF** (incl. Draco and Meshopt compression), **OBJ with MTL and textures**, **STL** (turned upright: Z-up), **FBX** (best effort). **BLEND** shows an explanation + Open.
- Controls: left drag rotate, right drag pan, wheel zoom, Reset (R), Fit (F), Wireframe (W), Grid (G), Background (B: dark/deep/slate/light), Light presets (L: Studio/Neutral/Dramatic), Info panel (I), Fullscreen (F11), previous/next model (←/→), Open, Esc closes. Background and light are remembered.
- Info panel: format, file size, dimensions, vertices, triangles, meshes, materials, textures, animations.
- **Models inside folders and archives load with their textures without extracting** — relative paths (`../textures/x.png`) resolve inside the item, and textures referenced by an absolute path from the artist's PC are found by file name inside the item (`IModelFileSource`: single file / folder / archive).
- **Security (two layers)**: the page's Content-Security-Policy only allows LIMBOFILES' own scripts (import map by hash) and model data from `model.limbofiles`; the host blocks every other request, navigation, pop-up, download and permission prompt, and disables devtools, context menu and browser shortcuts. Model paths go through the archive sanitizer + `PathGuard`, so the viewer can never read outside the item. Verified in the app: a glTF that tries to load data from the internet is refused.
- Read-only: nothing is written back; wireframe only changes materials in memory.
- WebView2 cache lives in `LIMBOFILES\Cache\WebView2`.
- `THIRD_PARTY_NOTICES.md` lists every bundled library and licence.

## Step E — what was built

- **Working copies (Workspace)**: other apps never get a vault original. Open / Open with… / drag-out copy the file — or, for project files (.blend, .gltf, .obj, .fbx, .usd, .max, .c4d, …) inside a folder or archive, the **whole folder/archive** so linked textures and libraries keep their relative paths — to `LIMBOFILES\Workspace\Sessions\{id}` as normal editable files. Archive files open without extracting them into the vault. Schema v4: `sessions`, `session_files`, `app_preferences`.
- **Open with…** dialog: the apps Windows lists for that file type (with icons; default first), *Browse for a program…*, *Other Windows apps…* (Windows' own dialog, incl. Store apps), "only this file" vs "whole folder/archive", and **Always use this app for .ext** (remembered). **Open** uses the remembered app or the Windows default.
- **Sessions** page (sidebar): every working copy with its app and whether it is still running (when Windows reports a process), changes detected automatically while LIMBOFILES runs (file watcher, debounced) and on demand: changed / new / removed files.
  - **Import changes…** adds changed and new files as **new items**; the original is never overwritten; imported files aren't offered again unless edited again.
  - **Close session…** deletes the working copy — asks first, warns when the app is still running, and warns with a stronger confirmation when edits were never imported.
  - Open again, Show in Explorer, Check for changes.
  - Details panel shows "In use: N working copies"; deleting an item mentions its working copies (they are kept).
  - Status bar: number of sessions and workspace size.
- **Drag-out**: drag an item, a quick-menu entry or a file inside a folder/archive out of LIMBOFILES into Blender, Photoshop, Unreal, Explorer… — the other app receives a working copy (an unchanged earlier drag-out copy is reused). Dragging back onto LIMBOFILES is ignored.
- **Tray & start-up** (Settings → Running in the background, both off by default): keep running in the notification area when the window is closed; start (hidden, in the tray) when signing in to Windows. Tray menu: Open, Quick menu, Exit. A second launch brings the running LIMBOFILES forward instead of showing a message.
- Verified in the app with a stand-in editor: it received the workspace copy (never the vault path), its edit was detected ("1 changed"), "Fake Editor was closed" was shown, Import changes created a new item with the edit while the original stayed unchanged and read-only, closing the session removed only that working copy.

## Step F — what was built

- **Save to folder…** (details panel, Ctrl+S): copies the item to a folder you pick — folders with their whole structure (empty sub-folders too). Every file is written under a temporary name, read back and compared (SHA-256) with the source *and* with the hash recorded at import, then renamed. Existing files are **never overwritten** ("name (2).ext"). A damaged stored copy is refused instead of saved. Saved files are normal (not read-only) and keep Windows' download mark.
  - After a complete, verified save LIMBOFILES asks whether to also remove its own copy (default: keep). Saving never removes anything by itself.
  - The details panel shows **Saved to** (path and time); the picker reopens in the last folder used.
- **Save selected…** inside the contents browser (Ctrl+S there): saves the selected files/folders of a folder or archive with their sub-structure — archives are unpacked only into LIMBOFILES' staging folder for the copy, not into the vault.
- **Save changes to folder…** on the Sessions page: saves a working copy's changed and new files. Saved edits count as kept, so they no longer block closing/deleting — until they change again.
- **Delete** now shows exactly what goes: the item, everything extracted from it, and its working copies **without changes** whose app isn't running. Working copies with edits that were never imported or saved, or still open in an app, are **kept** and named in the dialog. Everything is checked again right before deleting, so edits made while the dialog was open are never lost.
- **Empty LIMBOFILES** (Settings → Storage location): a dialog with the totals (items, extracted data, working copies, space freed) and what is kept and why; **Keep pinned items** (on by default); the button only works after ticking "I understand … can't be recovered". Working copies with unsaved edits or an open app are never touched. Files outside LIMBOFILES are never touched.
- Settings → storage now lists working copies and their size.
- Verified in the app (scratch vault): save with a name clash (existing file untouched, copy "poster (2).png" byte-identical), save + remove, Save selected of a folder inside a ZIP (no extraction into the vault, staging cleaned), Empty with a pinned item kept, normal Delete.
## Step G — what was built

- **Light theme** (Settings → Appearance: Dark / Light / Match Windows). The colours moved into two token files, `Themes/Tokens.Dark.xaml` and `Themes/Tokens.Light.xaml` — same keys, same official palette with the roles flipped (dark brand colours become text/accents, Mint tints become surfaces). A theme change applies after **Restart now** (the app restarts itself); thumbnails are re-made once for the new tile colour. Dark stays the default.
- **Multi-select** in the item grid/list: Ctrl+click, Shift+click, Ctrl+A. The details panel then shows the selection (count, size, types) with **Save all to folder…** (one folder, every file verified, name clashes get "(2)"; afterwards you may remove the saved ones), **Delete selected** (lists the items and protects working copies as in step F) and **Compare side by side**.
- **Image compare** (select exactly two images): both images side by side with one shared zoom and pan, Fit / 1:1 / Swap / background (checkerboard, dark, light), **Match size** (on: different resolutions shown at the same size; off: same pixel scale), keys 0, 1, S, B, M, +/−, Esc.
- **Settings → Saving**: the folder "Save to folder…" starts in (follows your last save, can be changed). Shortcut list mentions Ctrl+S.
- **App icon**: placeholder brand mark (Mint "L" on Dark Plum) in `src/LimboFiles.App/Assets/LIMBOFILES.ico` — replaced by your logo in v0.3.2.
- **Installer** (`installer/`): `build-installer.ps1` publishes a self-contained 64-bit package (`LIMBOFILES-Setup` folder + zip, ~80 MB zipped; `-FrameworkDependent` for a small one that needs the .NET 10 Desktop Runtime). In the package, **Install LIMBOFILES.cmd** installs per user without admin rights to `%LOCALAPPDATA%\Programs\LIMBOFILES`, adds a Start menu shortcut (optional desktop one) and a Settings → Apps entry. Uninstall removes program, shortcuts, the start-with-Windows entry and the Apps entry, and **keeps your stored files** unless you pass `-RemoveData` and type DELETE. Installing refuses to run while LIMBOFILES is open and never overwrites a folder that holds other files.
- Verified: light and dark screens, theme switch + restart, two-image compare, multi-select panel, package build, install → run → refused re-install while running → uninstall into a scratch folder (no Start menu or registry changes made on this PC).
## After step G — favourite apps and "Open in" (your request)

- **Open in …**: the Open button names the app it will use — LIMBOFILES' own default for that file type if you set one, otherwise Windows' default. Your Windows defaults are never changed.
- **Favourite apps** ("OPEN IN" row in the details panel and in the archive/folder browser): one click opens a working copy in that app; **Ctrl+1…9** open in favourite 1…9. The button of the app that is the default for the selected file is outlined.
- **Arrow menu next to Open**: your favourites, *Other app for .ext…* (the Open with window), *Default app for .ext in LIMBOFILES* (pick a favourite or go back to Windows' default), *Add a favourite app…*, *Manage favourite apps…*.
- **Settings → Favourite apps** (top of Settings): add (browse for the program), reorder with the arrows, remove, and type the file types each app opens by default ("Default for: .ai, .eps, .svg" — a type moves over if another app had it).
- **Open with window**: new tick box "Add this app to my favourite apps".
- Schema v5 (automatic upgrade): `favourite_apps` table. Version 0.1.2.
- Drag-out now uses the Windows shell's own file object (same as File Explorer) and the log records what the other app accepted.
- Verified on a test vault with the stand-in editor: add favourite, set default via the menu and via Settings, one-click open, favourites still there after a restart, buttons switch off with several items selected.
## After step G — suggested apps (your request)

- **Suggested for .ext** row under "OPEN IN": the apps Windows itself recommends for the selected file type (the top of Windows' own "Open with" list, without the generic programs Windows lists for every file, and without Windows' "Pick an application" window). One click opens a working copy; the **star** makes it a favourite. Suggestions also appear in the arrow menu and can be chosen there as the LIMBOFILES default for that type.
- **Blender for 3D files**: for .fbx, .obj, .glb, .gltf, .stl and .ply LIMBOFILES suggests your newest Blender (found via Windows and the Blender Foundation folder) and starts it with a small import script — Blender can't *open* those formats, it *imports* them into a new, empty scene. This also applies when Blender is a favourite or the default app. Tested headless with Blender 3.6, 4.5 and 5.2 (5.x uses its new built-in FBX importer; the old one crashes on FBX files with lights).
- Not suggested: Unreal and Unity (they only open projects — drag files into their Content Browser instead), ZBrush and Marmoset (opening a file from outside isn't verified).
- Details panel preview is a little lower (160 px) so the file info stays visible above the extra buttons. Version 0.1.3.
## After step G — storage locations (your request, v0.2.0)

- **Storage locations** (Settings → Storage locations, and the switcher at the top of the sidebar): LIMBOFILES can have several storage folders (vaults), e.g. one per drive or project. One is open at a time. **Activate** closes the current one (LIMBOFILES restarts) — it stays in the list with all its files, so you can always switch back. **New location…** starts an empty one (an empty folder is used as is; a folder with other files gets a "LIMBOFILES" sub-folder) and copies your favourite apps, default apps and settings to it. **Add existing…** adds a LIMBOFILES folder that already exists (e.g. on an external drive). **×** only removes a location from the list — its folder is never deleted. Locations can be renamed in the list.
- The list lives outside every vault in `%LOCALAPPDATA%\LIMBOFILES-locations.json`. A location whose drive isn't connected stays listed as "not available"; at start-up LIMBOFILES then opens the first available one and says so — it never creates an empty vault on a missing drive. Network folders are refused as storage (the database needs a local drive).
- Schema v6 (`inbox_files`). Header: the Quick button is compact (icon + key) to make room for Fetch. At most 6 suggested apps.
- Verified on a test vault: a new location was created and opened (restart), and switching back via the sidebar brought the items back.
## After step G — Fetch shows a folder directly (your request, v0.2.1)

- **Fetch** (header; the arrow next to it lists your folders and "Choose another folder…") and **FOLDERS** (sidebar) show a folder from your PC — like Downloads — **directly, without copying**: every file and every sub-folder, with search inside, thumbnails, preview (images, GIF, SVG/PDF, 3D), "Open in" / favourite and suggested apps, and drag-out — all on the **real files** (no working copies). The first Fetch asks which folder; **Fetch** inside the folder reads it again. Several folders can be added (+ Add); right-click one in the sidebar, or use Settings → Folders, to stop showing it (the folder isn't changed).
- **Delete** in such a folder (button or Delete key) moves the selected files/folders to the **Recycle Bin** after a confirmation (on a network drive: permanently, and the dialog says so). **Keep a copy** copies selected files into LIMBOFILES; they also stay in the folder. **Explorer** shows the selected file in File Explorer.
- Linked sub-folders (junctions/symlinks) are listed but never entered, so LIMBOFILES never reads outside the chosen folder; hidden/system files are skipped; up to 50,000 entries.
- This replaces the copying "inbox Fetch" of 0.2.0 (never released): with Downloads (here: 587 files, 33 GB) copying would have doubled the space.
- New location… in Downloads, Desktop or Documents now asks what you mean: **Show it with Fetch** (no copying) or **Use as storage location** (allowed, your choice). (v0.2.2) The empty vault accidentally created in Downloads\LIMBOFILES was removed and "Downloads" taken off the location list.
- Verified with your real Downloads in a test vault (read-only): 587 files and 5 folders listed (folders first) in ~2 s, nothing copied, GIF preview and "Open in Firefox" for the real file.
- **(v0.2.3, your request)** Everything at the top of a shown folder now also appears in the **LIBRARY**: All Items, Images, Archives, Documents, Videos, 3D Models, Vectors and Other Files, with thumbnails, still **without copying**. Tiles show the folder name ("· Downloads") instead of a date; sub-folders appear as one folder tile (open it to see inside). The library re-reads the folders at start, on **Fetch**, and when you switch back to LIMBOFILES (at most every 5 s). For such a file the details panel offers **Keep a copy in LIMBOFILES** and **Delete (Recycle Bin)**; Save/Pin are only for stored items. The bottom bar shows "N items · M in folders"; "used" and the location card count only what LIMBOFILES stores.
- **(v0.2.4, your report: "I can't open WinZip files in LIMBO anymore")** In 0.2.3 a zip shown from Downloads opened in 7-Zip/WinZip instead of inside LIMBOFILES. Now **double-click / Browse contents** on such a zip (in the library or inside the opened Downloads folder) takes a verified copy of **just that zip** into LIMBOFILES and opens it inside the app as before: browse, preview, open and **drag files straight into other apps**. The original zip stays in Downloads; the library then shows the zip once (as the stored copy), and opening it again reuses that copy. Verified on a test folder (library and folder view; second open reused the copy, original untouched).
- **(v0.2.5, your request: see the photos inside a zip)** Inside a zip or folder the contents now show as **tiles with large previews** of the photos (like the library), with a **tiles / list** switch next to "Search inside…" (remembered; list keeps sizes, packed size and dates). Thumbnails come straight from the zip, nothing extracted (ZIP files up to 16 MB each; 7Z/RAR show previews once extracted). Clicking a photo still shows the big preview in the panel on the right. Verified with a test zip of 11 PNGs + a sub-folder.
- Verified on a test vault with your Downloads linked: All Items 506 (4 stored + 502 from Downloads), Images 96, Archives 119, Videos 16, 3D Models 34; image thumbnails, the details panel and suggested apps for a Downloads PNG; the vault still held only its 4 own files afterwards.
## After step G — quick menu from the background (your request, v0.2.6)

- LIMBOFILES now **keeps running in the tray** when you close the window, and **Ctrl+Alt+L** (change it in Settings → Shortcuts) opens a **small floating quick menu over whatever program you're in** — the main window stays hidden. It opens centred near the top of the screen your mouse is on; **Esc**, pressing the shortcut again, or clicking somewhere else closes it.
- **Click or Enter** on an item opens it straight **inside LIMBOFILES**: a zip or folder opens on its contents (a zip from Downloads via a copy of just that zip, as in 0.2.4), an image / SVG / PDF / 3D file opens in the viewer, anything else is selected in the main window with "Open in" ready. **Ctrl+Enter** opens it in the Windows default app (main window stays hidden), **Shift+Enter** just shows it in the list, **Ctrl+P** pins it. **Drag** an item from the small menu straight into another app (a working copy, as from the main window); after a drop the menu closes.
- **Tray icon**: left-click opens the quick menu; right-click shows *Quick menu* (with the shortcut), *Open LIMBOFILES*, *Start with Windows* (tick on/off) and *Exit LIMBOFILES*.
- **New defaults**: keep running in the tray **on**, shortcut **Ctrl+Alt+L**, **Start with Windows on** (switched on once, the first time 0.2.6 runs for your Windows account; turning it off later stays off). Older settings are upgraded once (settings version 2); a shortcut you chose earlier is kept. Test runs (`LIMBOFILES_VAULT_ROOT`) never touch the Windows start-up list. The uninstaller also removes the small `HKCU\Software\LIMBOFILES` marker.
- The in-app quick menu (Q) does the same on Enter (open inside LIMBOFILES).
- **(your report while testing)** The LIBRARY buttons didn't work while a folder (e.g. Downloads) or zip was open. Now clicking any category — also the one already highlighted — closes the open folder/zip (and Settings/Sessions) and shows that part of the library. Verified on a test vault (another category, and a real click on the highlighted one).
- Verified on a test vault (shortcut simulated with its Windows message, no keystrokes to other apps): the floating menu appears over other windows; clicking *photos.zip* opened its contents with tiles; typing "Some" + Enter opened the folder; "photo.png" + Enter opened the viewer, also with the main window hidden in the tray; Esc, the shortcut again and clicking elsewhere close it; Ctrl+P pinned and Shift+Enter selected the item; Settings reports "Active — press Ctrl+Alt+L anywhere in Windows"; the Run key was untouched. **Not tested by me:** the real key press while another app is in front, the tray icon clicks, drag-out from the small menu into another app, and Start with Windows after signing in again.
## After step G — new look, zips first (your request, v0.3.0)

- **Redesign** after your three example screenshots (mockup v3 approved): **three panes** — sidebar left, thumbnail grid in the middle, inspector right — in the **same neutral greys with a blue accent** as the examples (the old plum palette is gone; dark and light theme both changed, the title bar stays dark).
- **Sidebar**: storage location at the top (click to switch), **Fetch** and **+** (import files/folder, move files in, show a folder) as small icon buttons; *Open now* shows the zip or folder that is open, with × to close; *Library* with counts; *Folders* (e.g. Downloads) with **coloured folder icons** and a + to add one; Sessions and Settings at the bottom.
- **Middle**: the category name with its summary underneath, a **tile-size slider** (remembered, 120–300 px), sort, tiles/list and search. Tiles have rounded thumbnails with a type label (ZIP, PNG, FOLDER…) and the folder it comes from; a hover outline, a **blue outline** when selected, and a blue **"Drag out"** chip on hover.
- **Zips first** (your most important use): selecting a zip or folder gives one blue main button **"Open contents"**; opening it in another program is now only a small **"Open with another app…"** button. Inside a zip a blue bar says *"Browsing brushes.zip without extracting. Drag any file straight into Photoshop, Illustrator, Blender or the desktop — the zip stays untouched."*, the path shows as clickable breadcrumbs, and the inspector shows the file's large preview, **"Inside brushes.zip › textures — not extracted"**, a blue drag hint and the "Open in" apps. A folder inside the zip gets an **"Open folder"** button. Extract/Save/Remove extracted stay in the row above the tiles.
- **Inspector**: large preview (drag it out, double-click to preview), a **colour strip** of the image's main colours (click a swatch to copy its #hex), name, where it comes from ("Stored copy…" / "The real file in Downloads — not copied"), Open/Preview/Pin/Save/Delete, and **Properties**.
- Thumbnails are regenerated once for the new background colour.
- Verified on a test vault: library, zip selected, zip contents, a folder inside the zip, a PNG inside the zip (preview, colours, drag hint, suggested apps), the tile-size slider; the "Open folder" button entered the folder. **Not tested by me:** dragging a file out of the zip into a real Photoshop/Illustrator/Blender (the drag code itself is unchanged since 0.2.x), and the light theme visually.

## After v0.3.0 — code preview (your request, v0.3.1)

✅ **Approved** by the product owner on 2026-12-05 ("Ja, goedgekeurd").

- **Read-only code preview** (mockup approved) for HTML, CSS, JavaScript/TypeScript, Java, C#, C/C++, shaders (GLSL/HLSL/USF), Python, PHP, Go, Rust, Lua, GDScript, PowerShell/batch/shell, JSON, XML/XAML/.uproject, YAML/TOML/INI, SQL and Markdown/plain text. Works for library files **and files inside a zip** (read straight from the zip, nothing extracted).
- **New "Code" category** in the library (icon `{ }`); JSON and XML moved there from Documents (database schema v7 moves files already stored). Markdown, TXT and CSV stay in Documents but get the same text preview.
- **Inspector**: a coloured code box (first 300 lines) with a header like *"HTML · 17 lines · UTF-8"*, double-click or Space for the whole file, and a **Copy code** button (status bar: *"Copied 17 lines of index.html."*).
- **Preview window** in code mode: line numbers, colours, a list *"Files here"* on the left, ←/→ (and the arrows) to step through the files — also past images, the window switches mode by itself; **Find** (Ctrl+F, Enter/F3 next, Shift = previous, "1 of 2"), **Wrap lines** (W, remembered while LIMBOFILES runs), **Copy all**, **Open in app** (the default app gets a working copy). Esc clears the search, then closes.
- Text is read as UTF-8 / UTF-16 (BOM) or old Windows-1252; files containing NUL bytes (binary) say *"Not a text file"*; files over 4 MB are not previewed (open them in an app).
- Editor: AvalonEdit 6.3 (MIT licence) with LIMBOFILES' own colours (`Code.*` keys in both themes).
- Verified on a test vault: Code category, inspector for a loose .py and an index.html inside a zip, Copy code (clipboard checked), Preview window with Find, Wrap, stepping HTML → JSON → CSS inside the zip and HTML → PNG → Python in the library. A one-line CSS rule (`:root { --accent: #3d86f0; }`) was coloured wrong and is fixed. **Not tested by me:** the light theme's code colours, very large files near 4 MB, Open in app with a real editor.

## New logo (your artwork, v0.3.2)

- Your ghost-file logo replaces the placeholder "L": `src/LimboFiles.App/Assets/LIMBOFILES.ico` now holds it at 16, 20, 24, 32, 40, 48, 64, 128 and 256 px (made from your 512 px PNG, saved next to it as `LIMBOFILES-logo.png`). It shows on the program file, the window title bars, the taskbar, Alt+Tab, the Start menu/desktop shortcuts and Apps & features (installer uses the exe icon).
- The tray icon is no longer drawn in code; it loads the same `.ico` at the tray's size (falls back to the Windows default picture if the file were ever missing).
- To change the logo later: replace `LIMBOFILES.ico` and rebuild — no code changes.
- **v0.3.3 (your feedback "mag iets groter, nog niet overal")**: the main window has its own title bar (38 px) with the logo at **24 px** and "LIMBOFILES" — Windows' own caption icon is fixed at 16 px. Minimise/maximise/close are still Windows' own buttons (snap layouts keep working); drag and double-click the bar as before; maximised windows are padded so nothing is cut off. The logo also shows in the **empty details panel** (instead of the ⓘ) and in the **quick menu** header. In-app pictures use `Assets/LIMBOFILES-logo.png` — replace that PNG (and the .ico) to change them. Verified by screenshots: normal and maximised window, quick menu; 276 tests pass. (Superseded in v0.3.4: every window now has it.)
- **v0.3.4 (your feedback "nog meer plekken")**: the title bar is one reusable piece (`Controls/LogoTitleBar.cs`) on **every window** — main, Preview (hides in fullscreen, comes back after), 3D viewer, Compare, Open with, Empty LIMBOFILES, choice dialogs. The logo also replaces the icons of the **empty library / drop zone** and an **empty zip or folder** ("Nothing here."), sits next to the **Settings** heading, and Settings ends with an **About** block (logo, version, one line about LIMBOFILES). **Notifications** ("LIMBOFILES is still running") now show the logo as their picture instead of Windows' blue "i" (TrayIcon passes the logo straight to Windows; falls back to a plain notification).
- Windows remembers the small icon at the top of a notification **per program location**, from the first notification it ever showed — so a LIMBOFILES that has always run from the same folder keeps showing the old "L" there. Verified: the same build run from a new folder shows the ghost. Installing with *Install LIMBOFILES.cmd* (new location, `%LOCALAPPDATA%\Programs\LIMBOFILES`) gives the right icon. **v0.3.5:** LIMBOFILES now tells Explorer on every start that its exe may have a new icon (`SHChangeNotify`), so Explorer stops showing a cached old icon — verified in your Explorer window (file list shows the ghost after the signal). The notification header is cached separately by Windows' notification system and does not react to this. **v0.3.6:** found where: on the first notification Windows registers `HKCU\Software\Classes\AppUserModelId\NotifyIconGeneratedAumid_…` (DisplayName "LIMBOFILES") with a PNG in `%TEMP%` and never updates that PNG. LIMBOFILES now redraws its own header PNGs as the logo (same pixel size, only when different) before each notification — verified: the old "L" PNG was put back, a notification from LIMBOFILES replaced it with the ghost, and the notification header shows the ghost. Installing is no longer needed for this.
- Verified by screenshots: main window (normal + maximised), Preview window incl. fullscreen and back, Settings heading + About, Empty LIMBOFILES dialog, quick menu, notification picture; 279 tests pass (new: the WinForms internals the logo notification relies on, and redrawing a stale header PNG once).
- Verified: title bar and the exe's icon show the new logo; 276 tests pass. **Not checked by eye:** the tray icon and the Start menu shortcut (Windows may cache the old icon until the shortcut is re-created by the installer).
## Changes to previously approved behaviour

| What | Before | Now | Approved |
|---|---|---|---|
| Dropping/importing a folder | Refused | Imported as one folder item | Architecture review |
| Stored originals | Writable | Read-only | Architecture review |
| Storage folder | `%LOCALAPPDATA%\LIMBO` | `%LOCALAPPDATA%\LIMBOFILES` (new layout) | Architecture review |
| Accent colour | Violet `#9D8CFF` | Official palette (Steel Blue / Mint) | Spec v1.0 |
| Enter / double-click on an archive or folder | Preview (images only) | Opens the contents browser | Step B |
| Preview window | Images only, fit-to-window | Full viewer (zoom/pan/prev-next/fullscreen) for images, GIF, SVG, PDF/AI | Step C |
| Open (default app) | Handed the read-only vault original to the app | Hands a working copy (session); also works for files inside archives without extracting | Architecture review (step E) |
| A second LIMBOFILES launch | Showed "already running" | Brings the running one to the front | Step E |
| Delete | Kept every working copy of the item | Also removes its working copies that have no changes and aren't open in an app; edited/open ones are kept and listed | Spec v1.0 §10 (step F) |
| Ctrl+S | Free (could be chosen as quick-menu key) | Save to folder | Step F |
| Item list selection | One item at a time | Several (Ctrl/Shift+click, Ctrl+A); Delete key and Ctrl+S act on all selected | Step G |
| Open button | "Open" (Windows default or remembered app) | "Open in <app>" with an arrow menu; LIMBOFILES-only default per file type | Your request (after step G) |
| Open with… button | Separate button in the details panel | In the arrow menu as "Other app for .ext…" (still a button in the archive toolbar) | Your request (after step G) |
| Ctrl+1…9 | Free | Open in favourite app 1…9 (can't be the quick-menu key) | Your request (after step G) |
| Storage location | One fixed folder | A list of locations; one open at a time, switch with restart | Your request (v0.2.0) |
| Delete inside a folder shown via Fetch | — | The real files go to the Recycle Bin (asks first) | Your request (v0.2.1) |
| Global quick-menu shortcut | Planned for step E | Available now in Settings (off by default); tray icon still step E | Your request |
| Global shortcut / tray click | Brought the main window forward with the quick menu | Opens a small floating quick menu over the current app; on by default (Ctrl+Alt+L) | Your request (v0.2.6) |
| Closing the window | Exited LIMBOFILES (tray off by default) | Keeps it running in the tray (on by default); Exit from the tray menu | Your request (v0.2.6) |
| Start with Windows | Off unless switched on | On by default (switched on once at first run) | Your request (v0.2.6) |
| Enter in the quick menu | Preview images, otherwise select | Open inside LIMBOFILES (zip/folder contents, viewer, or select) | Your request (v0.2.6) |
| Colours | Plum palette (Steel Blue / Mint) | Neutral greys with a blue accent, like your example screenshots | Your request (v0.3.0) |
| Zip / folder selected | Main buttons: Open contents **and** Open in <app> | One main button *Open contents*; another app only via the small *Open with another app…* | Your request (v0.3.0) |
| Delete button label | Delete from LIMBOFILES / Delete (Recycle Bin) | Delete / Recycle Bin (tooltip explains) | v0.3.0 (space) |
| JSON and XML files | Documents category | Code category (with code preview) | Your request (v0.3.1) |
| Preview / Space on code or text files | Not available | Code preview with find, wrap and copy | Your request (v0.3.1) |
| Drag-out from the quick menu | Planned for step A | Moved to step E (needs Workspace copies so originals are never handed out) | — reported |

## Tests

`dotnet test tests/LimboFiles.Tests` — 279 tests (Core, storage locations, folders shown directly, favourite apps and default file types, app suggestions and a real headless Blender import, save/verified export, theme token parity, session-aware delete and Empty, archives incl. malicious/corrupt samples, SVG sanitising, PDF rendering, 3D model file resolution and request policy, workspace sessions and change detection, app associations, image decoding, shortcuts, settings, cleanup, colour-strip extraction and tile size, code preview (formats, text decoding, colouring, schema v7), and a UI smoke test that loads every window).
