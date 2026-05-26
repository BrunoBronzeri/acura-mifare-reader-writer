# MifareCardWriter

Personalizes a blank (or previously written) Mifare Classic 1K card by collecting
operator input from the terminal, then writing the structured payload to **sectors 1
and 2** simultaneously, followed by setting the sector trailer (keys + access bits).

---

## What it does

1. Prompts the operator for all required fields before touching the card.
2. Displays a data summary — including a hex preview of block 0 and the computed
   CRC — and asks for confirmation.
3. Opens the serial port, enters a detection loop, and writes to every card
   presented until `Q` is pressed.

For each target sector (1 and 2) the write sequence is:

```
Authenticate  →  Write block 0  →  Write block 1  →  Write block 2  →  Write trailer (block 3)
```

Writing the trailer last is intentional: it changes the sector keys only after all
data blocks have been committed, so a power failure mid-write leaves the card in a
recoverable state.

---

## Data written

### Blocks 0–2 (identical in sectors 1 and 2)

| Block | Bytes | Field | Encoding |
|-------|-------|-------|----------|
| 0 | 0–4 | CPF | 11 digits stored as little-endian 40-bit integer |
| 0 | 5–6 | Issue date | Days since 01/01/2000, little-endian 16-bit |
| 0 | 7–8 | Validity | Days (default: 9999), little-endian 16-bit |
| 0 | 9 | Version | `uint8`, default 1 |
| 0 | 10–13 | Siscomex enclosure code | Little-endian 32-bit |
| 0 | 14–15 | Reserved | `0x00 0x00` |
| 1 | 0–15 | Reserved | All zeros |
| 2 | 0–13 | Reserved | All zeros |
| 2 | 14–15 | CRC-16/ARC | Covers blocks 0 + 1 + bytes 0–13 of block 2 |

### Block 3 — Sector trailer

| Bytes | Value | Purpose |
|-------|-------|---------|
| 0–5 | `303030303030` | KEY_A — grants read access to blocks 0–2 |
| 6–8 | Access bits | Computed from C1/C2/C3 nibbles per Mifare spec |
| 9 | GPB | General-purpose byte (`0x69` default) |
| 10–15 | `FFFFFFFFFFFF` | KEY_B — retained for administrative write access |

> **Warning:** once the trailer is written, the sector's KEY_A changes permanently.
> Future reads by `MifareCardReader` and `MifareCardInterpreter` will use
> KEY_A `303030303030`. Administrative rewrites must use KEY_B `FFFFFFFFFFFF`.

---

## Authentication fallback

Before writing, the tool attempts to authenticate with the **factory KEY_B
`FFFFFFFFFFFF`** first (fast path for blank cards). If that fails, it walks the
full key list in order:

```
KEY_A FFFFFFFFFFFF → KEY_A 303030303030 → KEY_A 000000000000
KEY_B FFFFFFFFFFFF → KEY_B 303030303030 → KEY_B 000000000000
```

This allows the tool to overwrite cards that were previously personalized.

---

## CRC algorithm

**CRC-16/ARC** — also known as CRC-IBM or CRC-16/LHA:

| Parameter | Value |
|-----------|-------|
| Polynomial | `0xA001` (reflected `0x8005`) |
| Initial value | `0x0000` |
| Input reflected | Yes |
| Output reflected | Yes |
| Final XOR | `0x0000` |

Coverage: 16 bytes of block 0 + 16 bytes of block 1 + first 14 bytes of block 2 =
**46 bytes**. The result is stored little-endian in bytes 14–15 of block 2.

---

## Operator prompts

| Prompt | Format | Default |
|--------|--------|---------|
| CPF | 11 numeric digits (dots/dashes stripped) | — (required) |
| Issue date | `DD/MM/YYYY` | Today |
| Validity | Integer 0–9999 | `9999` |
| Version | Integer 0–255 | `1` |
| Siscomex enclosure code | Unsigned integer 0–4 294 967 295 | — (required) |
| COM port | Integer | `1` |

---

## Usage

```
dotnet run --project MifareCardWriter
```

or, after building:

```
MifareCardWriter.exe
```

Press `Q` at any time after the detection loop starts to exit cleanly.

---

## Key constants (top of file)

| Constant | Default | Description |
|----------|---------|-------------|
| `FACTORY_KEY_HEX` | `FFFFFFFFFFFF` | Key used to authenticate blank cards |
| `FACTORY_KEY_TYPE` | `KEY_B (0x61)` | Key type for factory key |
| `FINAL_KEY_A` | `303030303030` | KEY_A written into the trailer |
| `FINAL_KEY_B` | `FFFFFFFFFFFF` | KEY_B written into the trailer |
| `TARGET_SECTORS` | `{ 1, 2 }` | Sectors written (change with care) |
