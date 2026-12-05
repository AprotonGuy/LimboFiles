# Third-party components

LIMBOFILES bundles these libraries. All are used unmodified.

| Component | Version | Licence | Used for |
|---|---|---|---|
| CommunityToolkit.Mvvm | 8.4.2 | MIT | View models |
| Microsoft.Data.Sqlite (+ SQLite) | 10.0.15 | MIT (SQLite: public domain) | Metadata database |
| VirtualizingWrapPanel | 2.5.4 | MIT | Item grid |
| SharpCompress | 0.50.12 | MIT | ZIP / 7Z / RAR / TAR / GZ reading |
| SharpVectors.Wpf | 1.8.6 | BSD-3-Clause | SVG rendering |
| WpfAnimatedGif | 2.0.2 | Apache-2.0 | Animated GIF playback |
| AvalonEdit | 6.3.0.90 | MIT | Code preview (read-only text view; colours are LIMBOFILES' own) |
| Microsoft.Web.WebView2 | 1.0.4078.44 | BSD-3-Clause (Microsoft) | Hosting the 3D viewer (uses the WebView2 Runtime that ships with Windows) |
| three.js | 0.170.0 | MIT (`src/LimboFiles.App/Viewer3D/vendor/THREE-LICENSE.txt`) | 3D viewer: rendering, controls, GLTF/OBJ/MTL/STL/FBX/Draco loaders |
| Draco decoder (part of three.js examples) | — | Apache-2.0 | Compressed glTF meshes |
| fflate (part of three.js examples) | — | MIT | FBX decompression |
| meshoptimizer decoder (part of three.js examples) | — | MIT | Meshopt-compressed glTF |

three.js was downloaded from the npm registry (`three-0.170.0.tgz`) and verified against the registry's SHA-512 integrity hash before use.
Not used on purpose: Ghostscript (AGPL — would require LIMBOFILES itself to be open source), so EPS files are not rendered.
