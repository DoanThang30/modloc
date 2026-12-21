# ModLoc

Open-source C# / .NET 10 localization linter, resumable batch translation pipeline, and Paradox / Hearts of Iron IV submod generator.

ModLoc automates translating Chinese-first or partially translated Paradox mods into standalone English submods while preserving game syntax, glossary terminology, `UTF-8 BOM` encoding, and `CRLF` line endings.

## Features

- **Clausewitz `.yml` Parser & Writer (`ParadoxYmlFormat`):** Handles `:0` version digits, unescaped inner quotes, trailing `#` comments, `\n` escapes, `CRLF` line endings, and mandatory `UTF-8 BOM` (`EF BB BF`).
- **Pluggable Format Contract (`ILocalizationFormat`):** Includes `ParadoxYmlFormat` and `JsonFlatFormat` for flat JSON localization files.
- **Two-Way CJK Scanner (`ModScanner`):** Detects both CJK characters leaking inside `l_english` files and missing keys/files from `l_simp_chinese`. Pure-token entries (such as `$NAME$`) are passed through without consuming LLM calls.
- **Game-Syntax Linter (`TokenLinter`):** Validates `$VAR$`, `[Script.Expression]`, `£icon`, `@TAG` flags, balanced `§Color...§!` markers, raw newline corruption, leftover CJK characters, and `UTF-8 BOM`.
- **Glossary Filtering (`GlossaryMatcher`):** Loads `.csv`, `.tsv`, or `.json` glossaries and sends only terms that actually appear in the active batch.
- **Resumable Batch Checkpoints (`BatchStore`):** Persists batches under `.modloc/batches/batch_XXXX.json` so interrupted runs resume where they left off and can also be translated offline.
- **OpenAI-Compatible Provider (`OpenAiCompatibleProvider`):** Works with OpenAI, Gemini, DeepSeek, or local Ollama via standard `/chat/completions` over `HttpClient`, with automatic lint-driven retries.
- **Non-Destructive Submod Builder (`SubmodBuilder`):** Generates a standalone submod folder plus matching `.mod` file declaring `dependencies` on the original mod so Steam Workshop updates never overwrite your translation.

## Solution Structure

- `src/ModLoc.Core` — Core library (`Formats`, `Linting`, `Glossary`, `Pipeline`, `Providers`, `Packaging`).
- `src/ModLoc.Cli` — `modloc` CLI tool (`scan`, `translate`, `lint`, `build-submod`).
- `tests/ModLoc.Tests` — xUnit unit and end-to-end pipeline tests.

## Quickstart

### Build & Test

```bash
dotnet restore
dotnet build -c Release
dotnet test -c Release
```

### Translate a Mod

```bash
# 1. Scan a mod directory and create resumable batch files
dotnet run --project src/ModLoc.Cli -- scan --mod "path/to/original-mod" --work ".modloc" --batch-size 40

# 2. Translate pending batches using any OpenAI-compatible API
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

After running `scan`, you can translate `translatedText` and set `status` to `"Translated"` directly inside `.modloc/batches/batch_*.json` using any external tool, then run `build-submod` without calling an API.

## License

MIT
