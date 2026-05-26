# MifareCardInterpreter

Reads **sectors 1 and 2** of a personalized Mifare Classic 1K card, decodes the
structured payload according to the *Anexo I* data layout, verifies the CRC-16
checksum, and emits a colored **access decision** (allow / deny) with the reason.

---

## What it does

For every card presented to the reader:

1. Reads sectors 1 (primary) and 2 (backup) using KEY_A `303030303030`, with
   automatic fallback to the full key list if the primary key fails.
2. If sector 1 is unreadable, falls back to sector 2 and logs a warning.
3. Decodes all fields from block 0 and computes the CRC-16/ARC over the 46 data
   bytes of the sector.
4. Prints the decoded fields plus raw block content.
5. Applies the access rules and prints a green **ALLOW** or red **DENY** result.
6. Optionally dumps all 16 sectors in raw hex/ASCII when `--raw` is passed.

---

## Output example

```
╔══ CARTÃO DETECTADO  SN: 0xA1B2C3D4 ══════════════════════╗
║
║  CPF            : 123.456.789-00
║  Data Emissão   : 15/03/2023
║  Validade       : 9999 dias  (Indeterminada)
║  Expira em      : 10/12/2050
║  Versão         : 1
║  Recinto Emissor: 12345
║  CRC Setor      : ✓ OK
║
║  [Bloco 0 raw]: 01234567890B270F270F01...
║  [Bloco 1 raw]: 00000000000000000000000000000000
║  [Bloco 2 raw]: 0000000000000000000000000087A3
║
║  ── DECISÃO DE ACESSO ──────────────────────────────────
║  ✓ ACESSO PERMITIDO — Válido até 10/12/2050.
╚══════════════════════════════════════════════════════════╝
```

---

## Data layout decoded

All fields are read from **block 0** of the sector:

| Bytes | Field | Decoding |
|-------|-------|----------|
| 0–4 | CPF | Little-endian 40-bit integer → 11-digit string with leading zeros |
| 5–6 | Issue date | Little-endian 16-bit days since 01/01/2000 → `DateTime` |
| 7–8 | Validity | Little-endian 16-bit integer (days); `9999` displayed as *Indeterminada* |
| 9 | Version | `uint8` |
| 10–13 | Siscomex enclosure code | Little-endian 32-bit integer |

CRC is read from bytes 14–15 of **block 2** and compared against a locally
computed CRC-16/ARC over the 46 data bytes of the sector.

---

## Access rules

Rules are evaluated in priority order. The first failing rule denies access.

| Priority | Rule | Result |
|----------|------|--------|
| 1 | CRC mismatch | **DENY** — card data is corrupted |
| 2 | CPF in cancelled list | **DENY** — card is cancelled |
| 3 | `IssueDate + Validity < Today` | **DENY** — card is expired |
| — | All rules pass | **ALLOW** |

The cancelled CPF list (`CancelledCPFs`) is a `HashSet<string>` defined at the
top of the file. Populate it at startup (e.g. from a file or database) to enforce
revocation without rewriting cards.

---

## CRC algorithm

**CRC-16/ARC** — same algorithm used by `MifareCardWriter`:

| Parameter | Value |
|-----------|-------|
| Polynomial | `0xA001` (reflected `0x8005`) |
| Initial value | `0x0000` |
| Input reflected | Yes |
| Output reflected | Yes |
| Final XOR | `0x0000` |

Coverage: 16 bytes of block 0 + 16 bytes of block 1 + first 14 bytes of block 2 =
**46 bytes**.

---

## Backup sector behavior

If reading sector 1 (primary) returns `null` — meaning every key attempt failed or
a reactivation failed mid-read — the interpreter automatically switches to sector 2
(backup) and prints a yellow `[AVISO]` warning. If both sectors fail, access is
denied with an error message.

---

## Raw dump mode

Pass `--raw` as a command-line argument to print a full hex/ASCII dump of all 16
sectors after the structured output:

```
MifareCardInterpreter.exe --raw
```

This uses the same key-discovery logic as `MifareCardReader` and is intended for
on-site diagnostics.

---

## Usage

```
dotnet run --project MifareCardInterpreter [--raw]
```

or, after building:

```
MifareCardInterpreter.exe [--raw]
```

Press `Q` during the detection loop to exit. The tool waits 2.5 seconds between
card reads.

---

## Key constants (top of file)

| Constant | Value | Description |
|----------|-------|-------------|
| `EPOCH` | `2000-01-01` | Origin date for issue-date decoding |
| `KEY_A` | `0x60` | Key type constant for KEY_A |
| `KEY_B` | `0x61` | Key type constant for KEY_B |
| `CancelledCPFs` | `HashSet<string>` | Revocation list — populate as needed |
