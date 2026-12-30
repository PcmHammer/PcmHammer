# PCM Hammer: notes for AI assistants

## Specifications to check changes against

- **Integrity checks** — [Docs/integrity-checks.md](Docs/integrity-checks.md). Read it before
  changing any read, write, verify or file-validation code. It defines which check (GM checksums,
  CRC32 per flash sector, CVN) each operation runs and what a pass or failure means. Its "Current
  state" section lists known deviations; its "Open decisions" are for the maintainer to settle.
  If your change alters any behaviour it describes, update the document in the same change.
- **Logging** — [Docs/logging.md](Docs/logging.md). Read it before changing what the library, a
  driver or a front end logs. It defines the user and debug streams, which layer logs which event
  and in what form (the protocol core logs exchange outcomes; drivers log TX at the send point and
  RX once in `Device.Enqueue`), and how links in user messages are sent and shown. It has the same
  "Current state" and "Open decisions" sections; update it in the same change.
