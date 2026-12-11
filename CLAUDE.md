# PCM Hammer: notes for AI assistants

## Specifications to check changes against

- **Integrity checks** — [Docs/integrity-checks.md](Docs/integrity-checks.md). Read it before
  changing any read, write, verify or file-validation code. It defines which check (GM checksums,
  CRC32 per flash sector, CVN) each operation runs and what a pass or failure means. Its "Current
  state" section lists known deviations; its "Open decisions" are for the maintainer to settle.
  If your change alters any behaviour it describes, update the document in the same change.
