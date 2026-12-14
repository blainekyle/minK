<h1 align="center"><img src="minkico-blue-120.png" height="60" alt="minK logo" /> minK</h1>

**Offline code editor with live web and Markdown preview.**

`minK` empowers local models to do more with less—pairing deterministic procedural scaffolding and context-minifying abstractions with full source transparency under the permissive [MIT License](LICENSE).

<img src="screenshots/mink-v12-workspace.png" alt="minK workspace showing top tab strip, linked multi-tab preview, Base64 folding, GPU hotspot temperature readout, and local Ollama agent" />

---
**NOT REQUIRED:**
- *Cloud subscription; account of any kind; internet connection; using AI assistance*

**SUPPORTED:**
- *AI-assisted editing using your own Ollama agent responsibly running on local hardware for work, not slop*
---

## Download & Install (Windows x64 — `v1.2.1`)

Download the self-contained Windows installers from [**GitHub Releases**](https://github.com/blainekyle/minK/releases/latest):

- **[`minK-Setup-1.2.1-win-x64.exe`](https://github.com/blainekyle/minK/releases/download/v1.2.1/minK-Setup-1.2.1-win-x64.exe)** *(Charcoal/Black Icon)* — Self-contained `.NET 8` + `Avalonia` + local `Monaco` editor package (no admin rights required for per-user install). Includes optional `"Open with minK"` Explorer context menus, Windows Default Apps registration, and the `mink` CLI shim on `PATH`.
- **[`minK-COAT-Setup-1.2.1-win-x64.exe`](https://github.com/blainekyle/minK/releases/download/v1.2.1/minK-COAT-Setup-1.2.1-win-x64.exe)** *(Optional Companion)* — **minK COAT** (*Create & Organize Agents Terminal*, tan icon) and optional standalone local chatbot app (**minK Chat**, green icon). Reads GPU VRAM, system RAM, and CPU capabilities, lists compatible open coder models with estimated power/speed/capability notes, writes Ollama settings to `minK`, and optionally adds **minK Chat** shortcuts to Start Menu / Installed Apps / Desktop.

---

## Screenshots

### 1. Frequency-Ranked `+ New ▾` Menu, `Recent... ▾` History & GitHub-Flavored Markdown Preview
<img src="screenshots/mink-v12-menus-markdown.png" alt="minK showing Markdown preview, white default canvas, frequency-sorted +New menu, Recent menu, and GPU temperature badge" />

### 2. `minK COAT` (*Create & Organize Agents Terminal*) — Hardware Detection & Model Setup
<img src="screenshots/mink-coat-v12.png" alt="minK COAT inspecting GPU VRAM, CPU, and RAM to filter compatible local coder models and update minK configuration" />

### 3. `minK Chat` — Standalone Local Coder Chat with Multi-Snippet Handoff
<img src="screenshots/mink-chat-v12.png" alt="minK Chat desktop window showing multi-snippet HTML and JavaScript output with Open in minK button" />

---

## Key Features

- **Top Tab Bar & Document Management**:
  - **Title-Bar Tab Strip**: Browser-style tabs in the top window frame (retaining Windows 11 Snap Layouts, window drag, and double-click maximize), with **`‹` / `›` overflow arrows** and mouse-wheel tab scrolling (no horizontal scrollbar), a **`+`** new-tab button beside the rightmost tab, and the command toolbar beneath.
  - **Far-Left `⌄` Tab Search & Recently Closed Menu (`Ctrl + Shift + A`)**: Filter **`Open Tabs`** and **`Recently Closed`** tabs (with `Ctrl + Shift + T` to restore closed disk files or unsaved buffers).
  - **Configurable Startup Workspace**: Opens a 3-tab interactive canvas demo (`index.html`, `style.css`, `script.js`) on first launch. Closing the demo `index.html` tab (or opening **Preferences**) lets you choose what future windows load by default: the demo workspace, a blank HTML document, a blank file of another supported language, or a custom starter file.
  - **Last-Tab & Unsaved-Changes Prompts**: Closing the last open tab (`×` or `Ctrl + W`) asks before exiting `minK`, and prompts to save modified buffers before closing a tab or window.
  - **Frequency-Ranked `+ New ▾` & `+` Dropdowns**: Create new files across **32 supported languages**; frequently used file types move to the top of the list (and `Ctrl + N` creates your top-ranked type).
  - **`Recent... ▾` Menu**: Reopen recent files with file-type icons, parent directory paths, full-path tooltips, deduplication, and list clearing.
- **Bundled Local Monaco Editor**:
  - Packaged locally in `wwwroot/monaco` with no external CDN requests. Includes HTML/XML auto-closing tags, CSS/SCSS/Less/JS/TS/JSON language workers, and syntax support for Markdown, YAML, Python, Rust, C/C++, C#, Go, Lua, Java, Kotlin, Swift, Dart, PHP, Ruby, WGSL, GraphQL, SQL, PowerShell, Shell, and Dockerfile.
  - **Linked File Hyperlinks & Context Menu (`Ctrl + Click` / Hover / `F12`)**: Local document references (`href="style.css"`, `src="script.js"`, CSS `@import`, JS/TS `import`/`require`, Markdown file links) are underlined in the editor—hover for a one-click **`↗ Open`** pill, `Ctrl + Click` (or `Alt + Click`), press `F12`, or right-click the line and select **`Open Linked File`** to open or focus the target tab.
- **Base64 & Long-SVG Folding, Asset Virtualization & Duplicate Guard**:
  - **Context-Minifying Asset Virtualization (`Base64AssetVault`)**: Replaces inline `data:...;base64,...` payloads with ephemeral content-addressed internal URLs (`https://mink.b64/asset-...`) before any Single-Pass, Scoped Team, or Ask prompt reaches Ollama, then restores exact `data:` URIs (with a post-turn leak check) before computing editor diffs.
  - **Duplicate Base64 Guard**: If an agent edit repeats an inline Base64 asset across multiple locations, `minK` prompts before expanding duplicate blobs so you can deduplicate the asset once in-file (Markdown reference definition, CSS custom property, or HTML inline asset map), extract and link it as an external file, or inline full copies.
  - **In-Memory WebView2 Asset Serving**: Serves embedded Base64 assets to the preview pane from memory over `https://mink.b64/*`, avoiding multi-megabyte HTML string re-parsing and WebView2's 2 MB `NavigateToString` limit while keeping saved files on disk as standard `data:...;base64,...`.
  - **Line-Level Gutter Folding (Base64 & SVGs > 256 Chars)**: Inline `data:...;base64,...` embeds and `<svg>` / `data:image/svg+xml,...` embeds longer than 256 characters display an amber folding caret (`▾` / `▸`) that collapses the body inline (`data:image/webp;base64,UklG…` or `<svg ...>…</svg>`) while leaving short SVGs (`≤ 256` chars) expanded, paired with a dynamic toolbar **`▸ Collapse Base64 / SVG`** toggle when collapsible embeds are present.
- **Detachable HTML, Markdown & SVG Preview + Linked Companion Files**:
  - Switch between **⚡ Live Edits** (updates as you type across open HTML/CSS/JS tabs and GitHub-Flavored Markdown `.md` files) and **💾 Last Saved State** (reflects saved state on `Ctrl + S`).
  - **Disk Fallback for Closed Linked Files**: Closing linked `.css` or `.js` tabs while their host `.html` tab remains open continues rendering those stylesheets and scripts from disk (and automatically drops them if moved or deleted from disk).
  - **Linked `minK Chat` Multi-Snippet Resolution (`snippets-manifest.json`)**: Clicking **`✎ Open in minK`** on multi-block responses in **minK Chat** records sibling relationships and virtual filename aliases in `%LOCALAPPDATA%\minK\ChatSnippets\snippets-manifest.json` so previewed HTML resolves companion scripts and stylesheets without filename collisions.
  - **Context-Aware Pane Visibility**: Hides the preview pane when editing non-previewable code/config tabs (`.py`, `.rs`, `.cs`, `.json`, `.yaml`, etc.) and restores it when switching back to `.html`, `.md`, or `.svg`.
  - **White Default Canvas & `🌙 Dark` Toggle**: Renders unspecified page backgrounds on a standard white browser canvas by default, with an optional **`🌙 Dark`** preview surface toggle.
  - **Inspect in Editor**: Right-click an element in the HTML or Markdown preview and select **🔍 Inspect in Editor** to jump to its source line in Monaco (or **🛠 Inspect with DevTools** for Chromium DevTools).
  - **⧉ Detach** into a separate window for multi-monitor layouts and **↙ Dock** back into the main window.
- **Local & LAN Ollama Agent + Scoped Team Pipeline**:
  - Defaults to `http://localhost:11434` (`qwen2.5-coder:7b`) and reloads `%APPDATA%\minK\settings.json` when updated by **minK COAT**.
  - **5-Minute Commissioning Warm-Up Queue**: Tracks timestamps when a model is newly configured or pulled (`/api/tags` `modified_at`). For 5 minutes after commissioning, **minK Chat** and **minK** hold prompts with **`Waiting for agent to come online...`** while weights load into VRAM instead of failing immediately on startup HTTP `500` responses.
  - **Scoped Team Pipeline (`✨ Auto Scope` / `🧩 Scoped Team` / `⚡ Single Pass`)**: Runs a procedural C# structural census (`<head>`, `<style>`, `<body>` top-level children, stray elements, or language-specific code blocks) so an Orchestrator turn plans non-overlapping chunk assignments from compact structural metadata, executes single-chunk workers sequentially (one active context at a time), supports mid-run **⏸ Pause Next** and **+ Note** steering inputs, and runs a targeted second pass only when workers flag cross-chunk dependencies.
- **GPU Hotspot Temperature Readout & Optional Thermal Pause**:
  - Toolbar badge displaying a GPU icon and current **GPU Hotspot °C** (or GPU Core °C) inside a color-coded border (**gray** `< 65°C`, **yellow** `65–82°C`, **red** `≥ 83°C`) when sensor data is available.
  - Reads user-space shared memory from **HWiNFO** (`GPU Hot Spot` / `GPU Junction`), **MSI Afterburner**, or **NVIDIA NVML** without driver installation or administrator privileges. Includes optional inter-turn thermal pause/resume hysteresis, laptop battery breathers, and Ollama `keep_alive` VRAM unloading.
- **Reversible Per-Line & Whole-Turn Diffs**:
  - AI edits to the active document highlight modified lines in the editor gutter.
  - Hover any highlighted line to open the inline action bar (`✓ Keep Edit` | `✕ Revert Edit` | `⟲ Cancel Turn`), revert an entire turn with **⟲ Cancel**, or reapply reverted turns with **↻ Restore**.
- **Preferences (`Ctrl + ,`) & Opt-In GitHub Updater**:
  - Configure font size, indentation (`2` or `4` spaces), word wrap, minimap, tag/bracket auto-closing, startup panes, default startup document, thermal thresholds, and confirmation prompts.
  - Manual **Check for Updates** button (checks GitHub Releases, verifies SHA-256 checksums, launches the installer, and exits `minK`), plus optional **Check on Launch** (off by default) and **Periodic Update Check** (`30`, `60`, or `120` day interval).
- **Color-Coded Icons & Windows CLI**:
  - Separate application icons for taskbar clarity: **Charcoal/Black** (`minK`), **Tan** (`minK COAT`), and **Green** (`minK Chat`).
  - Single-instance tab forwarding, Windows Default Apps registration, `Open with > minK`, Explorer context menus, and `mink` CLI (`PATH`) shim.

---

## CLI Usage (`mink`)

Works in **PowerShell**, **Command Prompt (`cmd.exe`)**, and **Git Bash**:

```powershell
mink                      # Launch minK (or focus running window)
mink index.html           # Open file in tab (creates on Ctrl+S if new)
mink index.html app.js    # Open multiple files in tabs
mink .                    # Open current folder in workspace explorer
mink -n project\          # Open in a new minK window
mink --wait file.txt      # Wait until window closes (e.g. git config --global core.editor "mink --wait")
mink --version            # Print version
mink --help               # Print CLI options
```

---

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Ctrl + N` | New Tab (uses your #1 most-used filetype; click `+ New ▾` or `+` to choose any of 32 types) |
| `Ctrl + W` | Close Active Tab (prompts before exiting if closing the only open tab) |
| `Ctrl + Shift + A` | Open `⌄` Search Tabs & Recently Closed Menu |
| `Ctrl + Shift + T` | Reopen Last Closed Tab (restores disk files & unsaved buffers) |
| `Ctrl + O` | Open File(s) |
| `Ctrl + S` | Save Active File |
| `Ctrl + Shift + S` | Save Active File As |
| `Ctrl + B` | Toggle Folder Explorer |
| `Ctrl + ,` | Open `minK` Preferences |
| `Shift + Alt + F` | Format Active Document |
| `F12` / `Ctrl + Click` | Open Linked File Under Cursor in Tab |
| `Enter` / `Shift + Enter` | Send Chat Prompt (or inject note during active Team run) / Insert Newline |

---

## Connecting to a LAN Ollama Server

To connect `minK` (or `minK COAT` / `minK Chat`) to an Ollama server on another machine on your local network:
1. On the host machine running Ollama, bind Ollama to the LAN interface by setting `OLLAMA_HOST=0.0.0.0:11434` and restarting Ollama.
2. In `minK`, open the **Agent** sidebar, click the `⚙` icon next to the model name (or click the Ollama status pill in the bottom bar), enter `http://<LAN-IP>:11434`, and click **Test & Fetch Models**.

---

## Cross-Platform Architecture & Porting Status

- **UI, Core & IPC**: `.NET 8` + `Avalonia UI 11` (`Skia`), `DiffPlex`, background Ollama streaming, and `System.IO.Pipes` single-instance IPC under the `mink` namespace.
- **Web Renderer Abstraction ([`IWebSurface`](minK/Controls/IWebSurface.cs))**:
  - **Windows (`win-x64`)**: Implemented via `WebView2` in [`PlatformWebView.cs`](minK/Controls/PlatformWebView.cs).
  - **Linux & macOS**: Compiles via the `.NET 8` SDK. Enabling the embedded Monaco surface and HTML/Markdown preview on non-Windows targets requires implementing an `OperatingSystem.IsLinux()` (`WebKitGTK` / `CEF`) or `OperatingSystem.IsMacOS()` (`WKWebView`) host branch inside [`PlatformWebView.cs`](minK/Controls/PlatformWebView.cs) and bridging `postToHost` / `message` events in [`wwwroot/monaco/index.html`](minK/wwwroot/monaco/index.html).

---

## Building from Source

**Prerequisite (all platforms):** [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (`8.0` or newer).

### Windows (`win-x64`)

```powershell
# Run unit tests & build
dotnet test
dotnet build -c Release

# Publish standalone win-x64 folder
dotnet publish minK/minK.csproj -c Release -r win-x64 --self-contained true -o dist/win-x64

# Compile both Windows Setup packages (dist\minK-Setup-1.2.1-win-x64.exe & dist\minK-COAT-Setup-1.2.1-win-x64.exe)
# Requires Inno Setup 6: winget install --id JRSoftware.InnoSetup -e --scope user
.\installer\build-installer.ps1
```

### Linux (`linux-x64` / `linux-arm64`)

**1. Install runtime dependencies** (Avalonia X11/Skia & WebKitGTK headers):

```bash
# Debian / Ubuntu
sudo apt update && sudo apt install -y libx11-6 libice6 libsm6 libfontconfig1 libwebkit2gtk-4.1-dev

# Fedora / RHEL
sudo dnf install -y libX11 libICE libSM fontconfig webkit2gtk4.1-devel

# Arch Linux
sudo pacman -S --needed libx11 libice libsm fontconfig webkit2gtk-4.1
```

**2. Publish a self-contained binary** (use `-r linux-arm64` on ARM64 machines):

```bash
dotnet publish minK/minK.csproj \
  -c Release \
  -r linux-x64 \
  --self-contained true \
  -p:DebugType=None \
  -p:DebugSymbols=false \
  -o dist/linux-x64

chmod +x dist/linux-x64/minK
```

**3. Install to `/opt/minK`, expose `mink` on `PATH`, and register desktop associations**:

```bash
sudo rm -rf /opt/minK && sudo cp -r dist/linux-x64 /opt/minK
sudo mkdir -p /opt/minK/Assets && sudo cp mink.04.svg /opt/minK/Assets/mink.svg

# CLI launcher on PATH
sudo tee /usr/local/bin/mink >/dev/null << 'EOF'
#!/usr/bin/env sh
for arg in "$@"; do
  case "$arg" in
    -v|--version|-h|--help|-w|--wait) exec /opt/minK/minK "$@" ;;
  esac
done
nohup /opt/minK/minK "$@" >/dev/null 2>&1 &
EOF
sudo chmod +x /usr/local/bin/mink

# FreeDesktop launcher & MIME associations
mkdir -p ~/.local/share/applications
cat > ~/.local/share/applications/mink.desktop << 'EOF'
[Desktop Entry]
Name=minK
Comment=Local web and code editor
Exec=/opt/minK/minK %F
Icon=/opt/minK/Assets/mink.svg
Terminal=false
Type=Application
Categories=Development;TextEditor;IDE;
MimeType=text/html;text/css;text/javascript;application/javascript;application/json;text/markdown;application/xml;image/svg+xml;text/x-python;text/plain;
EOF
update-desktop-database ~/.local/share/applications 2>/dev/null || true
```

### macOS (`osx-arm64` / `osx-x64`)

**1. Publish a self-contained binary** (use `-r osx-arm64` for Apple Silicon or `-r osx-x64` for Intel):

```bash
dotnet publish minK/minK.csproj \
  -c Release \
  -r osx-arm64 \
  --self-contained true \
  -p:DebugType=None \
  -p:DebugSymbols=false \
  -o dist/osx-arm64
```

**2. Package as a macOS `.app` bundle and ad-hoc sign** (required on Apple Silicon):

```bash
APP_BUNDLE="dist/minK.app"
rm -rf "$APP_BUNDLE"
mkdir -p "$APP_BUNDLE/Contents/MacOS" "$APP_BUNDLE/Contents/Resources"

cp -R dist/osx-arm64/* "$APP_BUNDLE/Contents/MacOS/"
chmod +x "$APP_BUNDLE/Contents/MacOS/minK"

cat > "$APP_BUNDLE/Contents/Info.plist" << 'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key>
  <string>minK</string>
  <key>CFBundleDisplayName</key>
  <string>minK</string>
  <key>CFBundleIdentifier</key>
  <string>dev.mink.editor</string>
  <key>CFBundleVersion</key>
  <string>1.2.1</string>
  <key>CFBundleShortVersionString</key>
  <string>1.2.1</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleExecutable</key>
  <string>minK</string>
  <key>NSHighResolutionCapable</key>
  <true/>
</dict>
</plist>
EOF

# Ad-hoc codesign for local Apple Silicon execution
codesign --force --deep --sign - "$APP_BUNDLE"
```

**3. Install to `/Applications` and expose `mink` on `PATH`**:

```bash
cp -R dist/minK.app /Applications/

sudo tee /usr/local/bin/mink >/dev/null << 'EOF'
#!/usr/bin/env sh
BIN="/Applications/minK.app/Contents/MacOS/minK"
for arg in "$@"; do
  case "$arg" in
    -v|--version|-h|--help|-w|--wait) exec "$BIN" "$@" ;;
  esac
done
"$BIN" "$@" >/dev/null 2>&1 &
EOF
sudo chmod +x /usr/local/bin/mink
```

---

## License

Released under the [MIT License](LICENSE).
