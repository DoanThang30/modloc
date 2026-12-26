# ModLoc Installation & Quick Start Guide

This guide walks you through downloading, installing, setting up, and translating a Hearts of Iron IV (HOI4) mod with ModLoc.

---

## Option 1: Direct Download (No .NET Required — Easiest)

When prebuilt releases are published on GitHub Releases:

1. Download the archive for your operating system:
   - **Windows:** `modloc-win-x64.zip`
   - **Linux:** `modloc-linux-x64.tar.gz`
   - **macOS (Apple Silicon):** `modloc-osx-arm64.tar.gz`
   - **macOS (Intel):** `modloc-osx-x64.tar.gz`
2. Extract the archive to any folder (for example `C:\Tools\modloc` or `~/modloc`).
3. **Run ModLoc:**
   - **Windows:** Double-click `modloc.exe` (or drag and drop your mod folder, `.zip`, or `.mod` file directly onto `modloc.exe`).
   - **macOS / Linux:**
     ```bash
     chmod +x ./modloc
     ./modloc
     ```

No coding tools or SDK installation required.

---

## Option 2: Install via Git (Build From Source)

1. Install the **.NET 10 SDK**: https://dotnet.microsoft.com/download/dotnet/10.0
2. Clone the repository:
   ```bash
   git clone https://github.com/DoanThang30/modloc.git
   cd modloc
   ```
3. Run the launcher script:
   - **Windows:** Double-click `run-modloc.bat` (or run `.\run-modloc.bat` in a terminal).
   - **macOS / Linux:**
     ```bash
     chmod +x ./run-modloc.sh
     ./run-modloc.sh
     ```
   - **Or run directly with `dotnet`:**
     ```bash
     dotnet run --project src/ModLoc.Cli -c Release
     ```

*(Tip: The first source run compiles ModLoc, which takes a few seconds. Subsequent runs are much faster.)*

---

## First-Run Provider Setup

The first time you run ModLoc, it guides you through choosing a translation provider and saves your settings locally (`%APPDATA%\modloc\config.json` on Windows, `~/.config/modloc/config.json` on Linux, `~/Library/Application Support/modloc/config.json` on macOS).

Supported providers:

| Option | Provider | API Key Required? | Notes |
| --- | --- | --- | --- |
| 1 | **OpenAI** | Yes | Default model: `gpt-4o-mini` |
| 2 | **Google Gemini** | Yes | OpenAI-compatible endpoint (`gemini-2.5-flash`) |
| 3 | **DeepSeek** | Yes | Strong Chinese-to-English quality (`deepseek-chat`) |
| 4 | **Ollama (Local / Free)** | **No** | Runs offline on your PC (`qwen2.5:14b`) |
| 5 | **Custom OpenAI-Compatible** | Optional | Any `/chat/completions` endpoint |

### Using Ollama (Free / Offline)

1. Install Ollama from https://ollama.com/download
2. Pull a strong Chinese-English model:
   ```bash
   ollama pull qwen2.5:14b
   ```
3. Run `modloc setup` and choose option `4` (**Ollama (Local / Free)**).

To change your provider or API key at any time, run:

```bash
modloc setup
```

---

## Step-by-Step: Translating a HOI4 Mod

### 1. Find Your HOI4 Mod Input

ModLoc accepts **any** of the following:
- **Mod folder** (contains `descriptor.mod` and/or `localisation/`)
  - *Steam Workshop example (Windows):* `C:\Program Files (x86)\Steam\steamapps\workshop\content\394360\<mod_id>`
  - *Local mod example (Windows):* `Documents\Paradox Interactive\Hearts of Iron IV\mod\<mod_name>`
- **`.zip` archive** of a mod
- **`.mod` descriptor file** (for example `Documents\Paradox Interactive\Hearts of Iron IV\mod\<mod_name>.mod`)

### 2. Launch ModLoc & Scan First

Start ModLoc (double-click `modloc.exe` / `run-modloc.bat`, or run `./modloc`). When prompted, paste or drag-and-drop your mod folder, `.zip`, or `.mod` file.

ModLoc will **always scan first** and display a report showing:
- Number of English (`_l_english.yml`) and Chinese (`_l_simp_chinese.yml`) files found
- Total CJK items needing translation
- Already-translated items resumed from previous checkpoints
- Remaining items and batch count

Nothing is sent to any API until you confirm after seeing the scan report.

*(Want to only scan without translating? Run `modloc run "<path>" --scan-only`.)*

### 3. Choose Output Mode

- **Standalone HOI4 Submod (Recommended):**
  Creates `<ModName>_English_Translation/` and `<ModName>_English_Translation.mod` in your HOI4 `mod/` folder (auto-detected). Your original mod is untouched, so Steam Workshop updates never overwrite your translation.
- **In-Place Translation (With Automatic Backup):**
  Writes translated `l_english` files directly into your mod folder after backing up every modified file to `<checkpoint_dir>\backups\<mod>_<timestamp>\` alongside a `backup_manifest.json`.
  *(If your input was a `.zip` archive, ModLoc writes a translated folder copy next to the `.zip` instead.)*

### 4. Translate & Auto-Lint

After you confirm, ModLoc translates in resumable batches, validates game syntax tokens (`$VAR$`, `[Script]`, `£icon`, `@TAG`, `§Color...§!`, `\n`), retries any broken entries automatically, writes `UTF-8 BOM` + `CRLF` files, and runs a post-build lint check.

### 5. Enable in HOI4 Launcher

If you used **Standalone HOI4 Submod**:
1. Open the Paradox / Hearts of Iron IV Launcher.
2. Add the generated `<Mod Name> English Translation` submod to your playset.
3. Keep **both** the original mod and the translation submod enabled.

---

## One-Command Mode (For Automation / Power Users)

```bash
# Scan, translate, build submod, and lint in one command
modloc run "path/to/mod_or_zip_or_dotmod" --mode submod --out "path/to/hoi4/mod" --yes

# Scan only
modloc run "path/to/mod" --scan-only

# Translate in-place with automatic backup
modloc run "path/to/mod" --mode in-place --yes
```

---

## Resuming Interrupted Runs

If a run is stopped or your network drops mid-way, just run ModLoc again with the **same mod input**. Already-translated batches are saved automatically under your checkpoint folder and skipped on re-run.

## Offline / Manual Batch Editing

After scanning, you can edit `translatedText` and set `"status": "Translated"` inside `<checkpoint_dir>/batches/batch_*.json` using any external tool, then run ModLoc again — it will see 0 remaining items and immediately build and lint your output without calling any API.

## Restoring In-Place Backups

If you chose **In-Place Translation**, ModLoc prints the exact backup folder path at the end of the run (containing `backup_manifest.json` and copies of all overwritten files). To revert, copy those files back into your mod folder and delete any newly listed files from `createdFiles`.
