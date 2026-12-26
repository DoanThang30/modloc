# ModLoc

Open-source C# / .NET 10 localization scanner, linter, resumable batch translation pipeline, and Hearts of Iron IV (HOI4) mod/submod translator.

Download ModLoc (prebuilt release or `git clone`), point it at a HOI4 **mod folder**, **`.zip` archive**, or **`.mod` file**, review the **scan report**, and translate everything into clean English with preserved Paradox game syntax, `UTF-8 BOM` encoding, and `CRLF` line endings.

> **New here?** Read the step-by-step **[INSTALL.md](INSTALL.md)** guide for direct downloads, `git clone` setup, Ollama (free local LLM) instructions, and HOI4 Launcher setup.

## How It Works

1. **Input anything:** Drop in a HOI4 mod folder, a `.zip` archive, or a `.mod` descriptor file.
2. **Scan first:** ModLoc scans every `_l_english.yml` and `_l_simp_chinese.yml` file, detects CJK leaks and missing keys, passes pure-token entries through, and shows a full scan report before any API call.
3. **Translate safely:** Runs resumable batch translation via OpenAI, Gemini, DeepSeek, Ollama (free/local), or any OpenAI-compatible API, with glossary matching and automatic token-lint retries.
4. **Output & auto-lint:** Outputs either a **standalone HOI4 submod** (recommended default, auto-detects your HOI4 `mod/` folder) or **in-place translation with automatic backup**, then runs a post-build lint check.

## Quick Start

### Guided Interactive Mode (Recommended)

```bash
# Run the interactive wizard (double-click modloc.exe or run-modloc.bat, or run:)
modloc

# Or pass a mod folder, .zip, or .mod file directly
modloc "path/to/your-hoi4-mod"

# Configure or change your translation provider anytime
modloc setup
```

### One-Command Pipeline

```bash
# Scan only (no API call)
modloc run "path/to/mod_or_zip_or_dotmod" --scan-only

# Scan -> Translate -> Build Standalone Submod -> Lint
modloc run "path/to/mod_or_zip_or_dotmod" --mode submod --out "path/to/hoi4/mod" --yes

# Scan -> Translate -> Update In-Place (with automatic backup) -> Lint
modloc run "path/to/mod" --mode in-place --yes
```

### From Source (Git)

```bash
git clone https://github.com/DoanThang30/modloc.git
cd modloc

# Windows: double-click run-modloc.bat (or run in terminal)
# macOS / Linux: ./run-modloc.sh
# Or directly:
dotnet run --project src/ModLoc.Cli -c Release
```

## Key Features

- **Universal Mod Input (`ModInputResolver`):** Accepts a mod folder, `.zip` archive (with Zip Slip protection & auto-unwrap), or `.mod` descriptor file (`path=` or `archive=`).
- **Guided First-Run Setup (`ConfigStore` & `ProviderPresets`):** Built-in presets for **OpenAI**, **Google Gemini**, **DeepSeek**, **Ollama (Local / Free)**, and custom OpenAI-compatible endpoints, saved locally.
- **Clausewitz `.yml` Parser & Writer (`ParadoxYmlFormat`):** Handles `:0` version digits, unescaped inner quotes, trailing `#` comments, `\n` escapes, `CRLF` line endings, and mandatory `UTF-8 BOM` (`EF BB BF`).
- **Pluggable Format Contract (`ILocalizationFormat`):** Includes `ParadoxYmlFormat` and `JsonFlatFormat` for flat JSON localization files.
- **Two-Way CJK Scanner (`ModScanner`):** Detects both CJK characters leaking inside `l_english` files and missing keys/files from `l_simp_chinese`. Pure-token entries (such as `$NAME$`) are passed through without consuming LLM calls.
- **Game-Syntax Linter (`TokenLinter`):** Validates `$VAR$`, `[Script.Expression]`, `£icon`, `@TAG` flags, balanced `§Color...§!` markers, raw newline corruption, leftover CJK characters, and `UTF-8 BOM`.
- **Glossary Filtering (`GlossaryMatcher`):** Loads `.csv`, `.tsv`, or `.json` glossaries and sends only terms that actually appear in the active batch.
- **Resumable Batch Checkpoints (`BatchStore`):** Persists batches per mod so interrupted runs resume where they left off and can also be edited/translated offline.
- **Non-Destructive Submod Builder (`SubmodBuilder`) & Safe In-Place Applier (`InPlaceModApplier`):** Either generate a standalone submod declaring `dependencies` on the original mod, or update files in-place with an automatic timestamped backup and `backup_manifest.json`.

## Solution Structure

- `src/ModLoc.Core` — Core library (`Config`, `Formats`, `Linting`, `Glossary`, `Pipeline`, `Providers`, `Packaging`).
- `src/ModLoc.Cli` — `modloc` CLI tool & interactive guided wizard (`run`, `setup`, `scan`, `translate`, `lint`, `build-submod`).
- `tests/ModLoc.Tests` — xUnit unit and end-to-end pipeline tests.

## Advanced 4-Step CLI Workflow

```bash
# Build & Test
dotnet restore
dotnet build -c Release
dotnet test -c Release

# 1. Scan a mod directory, .zip, or .mod file into resumable batch files
dotnet run --project src/ModLoc.Cli -- scan --mod "path/to/original-mod" --work ".modloc" --batch-size 40

# 2. Translate pending batches using saved config or environment variables
export MODLOC_BASE_URL="https://api.openai.com/v1"
export MODLOC_MODEL="gpt-4o-mini"
export MODLOC_API_KEY="YOUR_API_KEY"
dotnet run --project src/ModLoc.Cli -- translate --work ".modloc" --glossary "glossary.csv"

# 3. Package verified translations into a standalone HOI4 submod
dotnet run --project src/ModLoc.Cli -- build-submod --mod "path/to/original-mod" --work ".modloc" --out "path/to/hoi4/mod"

# 4. Lint generated localization files
dotnet run --project src/ModLoc.Cli -- lint --target "path/to/hoi4/mod/MyMod_English_Translation/localisation" --check-cjk
```

### Offline Mode

After running `scan` (or `run --scan-only`), you can translate `translatedText` and set `status` to `"Translated"` directly inside the batch files (`batches/batch_*.json`) using any external tool, then run `modloc` or `build-submod` without calling an API.

## License

MIT
