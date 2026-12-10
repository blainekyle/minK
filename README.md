<h1 align="center"><img src="minkico-blue-120.png" height="60" alt="minK logo" /> minK</h1>

**Offline-first code editor with live web & Markdown preview, hardware-aware local Ollama orchestration, and optional companion tools.**

<img src="screenshots/mink-v12-workspace.png" alt="minK v1.2.0 workspace showing unified custom title bar, linked HTML+JS preview, Base64 folding, live GPU hotspot flame indicator, and local Agent" />

---
**NOT REQUIRED:**
- *Cloud subscription; account of any kind; internet connection; using AI assistance*

**SUPPORTED:**
- *AI-assisted editing using your own Ollama agent responsibly running on local hardware for work, not slop*
---

## Download & Install (Windows x64 — `v1.2.0`)

Download the latest self-contained Windows installers from [**GitHub Releases**](https://github.com/blainekyle/minK/releases/latest):

- **[`minK-Setup-1.2.0-win-x64.exe`](https://github.com/blainekyle/minK/releases/download/v1.2.0/minK-Setup-1.2.0-win-x64.exe)** *(Charcoal/Black Icon)* — Self-contained `.NET 8` + `Avalonia` + offline `Monaco` code editor package (no admin rights required for per-user install). Includes optional `"Open with minK"` Explorer context menus, Windows Default Apps registration, and the `mink` CLI shim on `PATH`.
- **[`minK-COAT-Setup-1.2.0-win-x64.exe`](https://github.com/blainekyle/minK/releases/download/v1.2.0/minK-COAT-Setup-1.2.0-win-x64.exe)** *(Optional Companion)* — **minK COAT** (*Create & Organize Agents Terminal*, tan icon) + optional standalone local desktop chatbot app (**minK Chat**, green icon). Scans GPU VRAM / unified RAM / CPU capabilities, recommends compatible open coder models with honest power/speed/ability tradeoffs, syncs configuration directly into `minK`, and optionally installs **minK Chat** into Windows Start Menu / Installed Apps / Desktop.

---

## Screenshots (`v1.2.0` Suite in Action)

### 1. Frequency-Ranked `+ New ▾` Menu, `Recent... ▾` History & Live GitHub-Flavored Markdown Preview
<img src="screenshots/mink-v12-menus-markdown.png" alt="minK v1.2.0 showing live Markdown preview, browser-accurate white canvas, frequency-sorted +New menu, Recent menu, and live GPU thermal badge" />

### 2. `minK COAT` (*Create & Organize Agents Terminal*) — Hardware Profiler & Model Provisioner
<img src="screenshots/mink-coat-v12.png" alt="minK COAT hardware profiler scanning GPU VRAM, CPU, and RAM to rank open coder models and configure minK" />

### 3. `minK Chat` — Air-Gapped Local Coder Chatbot with Linked Multi-Snippet Handoff
<img src="screenshots/mink-chat-v12.png" alt="minK Chat standalone local desktop app showing multi-snippet HTML + JavaScript response with Open in minK handoff" />

---

## Key Features

- **Chrome-Style Top Tab Bar & Smart File Workflows**:
  - **Full-Viewport Top Title-Bar Tabs**: Browser-style rounded tabs across the custom Win32 top title bar (preserving native Windows 11 Snap Layouts, window drag, and double-click maximize), paired with **`‹` / `›` overflow arrows** and mouse-wheel tab panning (never a horizontal scrollbar), a **`+`** button hugging the rightmost tab, and the full-width command toolbar directly beneath.
  - **Far-Left `⌄` Tab Search & Recently Closed Menu (`Ctrl + Shift + A`)**: Instant **`🔍 Search Tabs`** filter across **`Open Tabs`** and **`Recently Closed`** tabs (with `Ctrl + Shift + T` to restore closed files or unsaved scratch buffers).
  - **Frequency-Ranked `+ New ▾` Dropdown**: Create new documents across **32 supported languages**—automatically promotes your most-used filetypes to the top of the menu (and sets `Ctrl + N` to your #1 most-used type).
  - **`Recent... ▾` Menu**: Quickly reopen recent documents with filetype icons, parent folder context, full-path tooltips, automatic deduplication, and one-click list clearing.
- **Offline Monaco Engine**:
  - Bundled 100% locally (`wwwroot/monaco`) with zero CDN calls. Includes HTML/XML auto-closing tags, CSS/SCSS/Less/JS/TS/JSON workers, Markdown, YAML, Python, Rust, C/C++, C#, Go, Lua, Java, Kotlin, Swift, Dart, PHP, Ruby, WGSL, GraphQL, SQL, PowerShell, Shell, and Dockerfile.
- **Collapsible Base64 Data Embeds**:
  - Inline `data:...;base64,...` blobs (single-line or multiline) display a dedicated amber folding caret (`▾` / `▸`) in the editor gutter and collapse right after the declaration + first 4 payload characters (`data:image/webp;base64,UklG…`) without dirtying the file or breaking Live Preview, Save, or Copy/Paste.
  - A dynamic **`▸ Collapse Base64 (N)`** / **`▾ Expand Base64 (N)`** button appears automatically in the top toolbar whenever the active document contains base64 embeds.
- **Detachable HTML, Markdown & SVG Live Preview + Linked Chat Snippets**:
  - Toggle instantly between **⚡ Live Edits** (updates in real time as you type across HTML/CSS/JS and GitHub-Flavored Markdown `.md` tabs) and **💾 Last Saved State** (strictly reflects disk state on `Ctrl+S`).
  - **Linked `minK Chat` Multi-Snippet Resolution (`snippets-manifest.json`)**: Clicking **`✎ Open in minK`** on multi-block web responses in **minK Chat** (such as an HTML page referencing `<script src="script.js"></script>` paired with a separate JS/CSS code block) records sibling relationships and virtual filename aliases in `%LOCALAPPDATA%\minK\ChatSnippets\snippets-manifest.json`, so `minK`'s preview resolves linked scripts and stylesheets automatically without cross-session filename collisions.
  - **Smart Context Auto-Hide**: Automatically hides the preview pane when editing non-previewable code/config files (`.py`, `.rs`, `.cs`, `.json`, `.yaml`, etc.) and restores it when switching back to `.html`, `.md`, or `.svg` documents.
  - **Browser-Accurate White Canvas & `🌙 Dark` Toggle**: Renders undefined page backgrounds on a standard plain white browser canvas by default, with a one-click **`🌙 Dark`** toggle next to `⚡ Live`.
  - **Inspect in Editor**: Right-click any element in the HTML or Markdown preview pane and select **🔍 Inspect in Editor** to jump straight to that element's source line in Monaco (with **🛠 Inspect with DevTools** alongside for full Chromium debugging).
  - One-click **⧉ Detach** into an independent floating window for dual-monitor setups, and **↙ Dock** right back into the split workspace.
- **Local & LAN Ollama Agent + Scoped Team Pipeline**:
  - Prefilled out of the box for `http://localhost:11434` (`qwen2.5-coder:7b`) with live hot-reload whenever **minK COAT** updates `%APPDATA%\minK\settings.json`.
  - **5-Minute Commissioning Warm-Up Queue**: Both **minK Chat** and **minK** track when a model was newly commissioned via **minK COAT**, `minK` Settings, or `ollama pull` (`/api/tags` `modified_at`). During a 5-minute warm-up leniency window while a fresh model unpacks and loads into GPU VRAM, prompts automatically stay queued with **`Waiting for agent to come online...`** instead of surfacing premature HTTP `500` runner-initialization errors.
  - **Scoped Team Pipeline (`✨ Auto Scope` / `🧩 Scoped Team` / `⚡ Single Pass`)**: Protects small (`<7B`) models and large documents from context saturation by running a fast procedural C# structural census (`<head>`, `<style>`, `<body>` top-level children, stray elements, and Base64 payload masking, or code blocks across 30+ languages), planning sequential chunk jobs with an Orchestrator turn, hibernating context between single-chunk workers, supporting mid-run **⏸ Pause Next** and **+ Note** steering injections, and running a targeted Pass 2 review when cross-chunk dependencies arise.
- **Live GPU Hotspot Flame Indicator & Zero-Privilege Thermal Guard**:
  - Always-visible toolbar thermal indicator featuring a GPU icon superimposed over a color-coded flame (**gray** when cool, **yellow** when warm, **red** when hot) alongside live **GPU Hotspot °C** (or GPU Core °C) readings when available.
  - Zero-privilege user-space sensor integration reading shared memory from **HWiNFO** (`GPU Hot Spot Temperature` / `GPU Junction Temperature`), **MSI Afterburner**, or built-in **NVIDIA NVML** drivers—with optional inter-turn thermal hysteresis (`Pause above °C` → `Cool down to °C`), laptop battery breathers, and automatic idle GPU VRAM unloading (`keep_alive`).
- **Granular & Whole-Turn Reversible + Restorable Edits**:
  - Every AI edit to the active document is highlighted inline with colored green/red line numbers.
  - **Hover** over any highlighted line to open the **Inline Hover Context Menu** (`✓ Keep Edit` | `✕ Revert Edit` | `⟲ Cancel Turn`), revert the entire turn with **⟲ Cancel**, or bring back canceled/partially reverted edits at any time with **↻ Restore**.
- **Essential Preferences (`Ctrl + ,`) & Opt-In GitHub Auto-Updater**:
  - Clean general settings panel for editor typography, indentation (`2` or `4` spaces), word wrap, minimap, HTML/XML auto-closing tags/brackets, startup layout, thermal thresholds, and confirmation dialogs.
  - Built-in **Check for Updates** button (queries GitHub Releases, verifies SHA-256 checksums, skips companion assets, launches the setup updater, and cleanly closes `minK`), plus optional **Check on Launch** (off by default) and **Periodic Update Check** mode (`30`, `60`, or `120` day cooldown timer).
- **Color-Coded Desktop Icon Family & Native Windows CLI**:
  - Distinct color-coded icons keep taskbar and Alt-Tab switching effortless: **Charcoal/Black** for `minK`, **Tan** for `minK COAT`, and **Green** for `minK Chat`.
  - Single-instance tab forwarding, Windows Default Apps (`RegisteredApplications` / `Capabilities`), `Open with > minK`, Explorer context menus, and `mink` CLI (`PATH`) registration built into the installer.

---

## CLI Usage (`mink`)

Works across **PowerShell**, **Command Prompt (`cmd.exe`)**, and **Git Bash**:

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
| `Ctrl + Shift + A` | Open `⌄` Search Tabs & Recently Closed Menu |
| `Ctrl + Shift + T` | Reopen Last Closed Tab (restores disk files & unsaved buffers) |
| `Ctrl + O` | Open File(s) |
| `Ctrl + S` | Save Active File |
| `Ctrl + Shift + S` | Save Active File As |
| `Ctrl + B` | Toggle Folder Explorer |
| `Ctrl + ,` | Open `minK` Preferences |
| `Shift + Alt + F` | Format Active Document |
| `Enter` / `Shift + Enter` | Send Chat Prompt (or inject note during active Team run) / Insert Newline |

---

## Connecting to a LAN Ollama Server

To connect `minK` (or `minK COAT` / `minK Chat`) to an Ollama server running on another machine on your local network:
1. On the host machine running Ollama, bind Ollama to your LAN interface by setting `OLLAMA_HOST=0.0.0.0:11434` and restarting Ollama.
2. In `minK`, open the **Agent** sidebar and click the `⚙` icon next to the model name (or click the Ollama status pill in the bottom bar), enter `http://<LAN-IP>:11434`, and click **Test & Fetch Models**.

---

## Cross-Platform Architecture & Porting Status

- **UI, Core & IPC**: Pure `.NET 8` + `Avalonia UI 11` (`Skia` rendering), `DiffPlex`, background Ollama streaming, and `System.IO.Pipes` single-instance IPC under the `mink` namespace—all cross-platform out of the box.
- **Web Renderer Abstraction ([`IWebSurface`](minK/Controls/IWebSurface.cs))**:
  - **Windows (`win-x64`)**: Complete out of the box via `WebView2` in [`PlatformWebView.cs`](minK/Controls/PlatformWebView.cs).
  - **Linux & macOS**: The solution compiles natively via the `.NET 8` SDK. To enable the embedded Monaco surface and live HTML/Markdown preview pane on non-Windows targets, implement an `OperatingSystem.IsLinux()` (`WebKitGTK` / `CEF`) or `OperatingSystem.IsMacOS()` (`WKWebView`) host branch inside [`PlatformWebView.cs`](minK/Controls/PlatformWebView.cs) fulfilling the [`IWebSurface`](minK/Controls/IWebSurface.cs) interface, and bridge `postToHost` / `message` events in [`wwwroot/monaco/index.html`](minK/wwwroot/monaco/index.html) (`window.webkit.messageHandlers`).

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

# Compile both Windows Setup packages (dist\minK-Setup-1.2.0-win-x64.exe & dist\minK-COAT-Setup-1.2.0-win-x64.exe)
# Requires Inno Setup 6: winget install --id JRSoftware.InnoSetup -e --scope user
.\installer\build-installer.ps1
```

### Linux (`linux-x64` / `linux-arm64`)

**1. Install native runtime dependencies** (Avalonia X11/Skia & WebKitGTK headers):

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

**3. Install to `/opt/minK`, expose the `mink` CLI, and register desktop file associations**:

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

# FreeDesktop launcher & "Open With" MIME associations
mkdir -p ~/.local/share/applications
cat > ~/.local/share/applications/mink.desktop << 'EOF'
[Desktop Entry]
Name=minK
Comment=Minimalist local-first web and code editor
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
  <string>1.2.0</string>
  <key>CFBundleShortVersionString</key>
  <string>1.2.0</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleExecutable</key>
  <string>minK</string>
  <key>NSHighResolutionCapable</key>
  <true/>
</dict>
</plist>
EOF

# Ad-hoc codesign so macOS Gatekeeper allows local Apple Silicon execution
codesign --force --deep --sign - "$APP_BUNDLE"
```

**3. Install to `/Applications` and expose the `mink` CLI**:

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
