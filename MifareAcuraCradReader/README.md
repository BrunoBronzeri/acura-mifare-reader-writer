# MifareCardReader

A diagnostic and inspection tool that performs a **full raw dump** of all 16 sectors
of a Mifare Classic 1K card. Every block is displayed in both hexadecimal and ASCII.
No data is interpreted or validated — this tool is intentionally format-agnostic.

---

## What it does

For each of the 16 sectors (0–15):

1. Attempts authentication by trying a prioritized list of key + key-type
   combinations until one succeeds.
2. Reads all 4 blocks (relative blocks 0–3) of the sector.
3. Prints each block's absolute and relative block numbers, hex content, and ASCII
   representation.
4. For the trailer block (rel=3), substitutes the key bytes (which the hardware
   returns as `000000000000`) with the key that was actually used for
   authentication, so the dump reflects the real access credential.

---

## Output format

```
┌─ Setor 01 ─────────────────────────────────────────────
│  Chave : KEY_A 303030303030
│  Bloco 04 (rel=0)
│    HEX  : 01234567890A000000270F000000000000
│    ASCII: .....................................
│  Bloco 05 (rel=1)
│    HEX  : 00000000000000000000000000000000
│    ASCII: ................
│  Bloco 06 (rel=2)
│    HEX  : 000000000000000000000000000087A3
│    ASCII: ................
│  Bloco 07 (rel=3) [TRAILER]
│    HEX  : 303030303030FF0780FFFFFFFFFFFF
│    ASCII: 000000......FFFFFFFFFFFF
└─────────────────────────────────────────────────────────
```

Special block labels:

| Label | Condition |
|-------|-----------|
| `[FABRICANTE]` | Sector 0, block 0 (manufacturer data, read-only) |
| `[TRAILER]` | Last block of every sector (rel=3) |

---

## Key discovery order

Keys are tried in the following order. The first one that successfully authenticates
the sector is used for all subsequent block reads within that sector.

| Priority | Key | Type |
|----------|-----|------|
| 1 | `FFFFFFFFFFFF` | KEY_A |
| 2 | `303030303030` | KEY_A |
| 3 | `000000000000` | KEY_A |
| 4 | `FFFFFFFFFFFF` | KEY_B |
| 5 | `303030303030` | KEY_B |
| 6 | `000000000000` | KEY_B |

If none of the keys succeeds, the sector is skipped and the loop stops (a failed
reactivation after an authentication attempt usually means the card has moved away).

---

## Hardware behavior note

Mifare hardware never returns the actual key bytes when a trailer block is read —
positions 0–5 and 10–15 always come back as `00`. This tool detects the trailer
block (`relBlock == 3`) and overwrites those positions in the display buffer with
the key that was used for authentication, producing a more useful dump.

---

## Usage

```
dotnet run --project MifareCardReader
```

or, after building:

```
MifareCardReader.exe
```

Press `Q` during the detection loop to exit. The tool waits 2.5 seconds after each
card dump before accepting the next card.

---

## Key constants (top of file)

| Constant | Value | Description |
|----------|-------|-------------|
| `SECTORS_1K` | `16` | Total sectors to dump |
| `BLOCKS_PER_SECTOR` | `4` | Blocks per sector (0–3) |
| `BLOCK_SIZE` | `16` | Bytes per block |
| `DEVICE_ADDR` | `0` | RS-232 bus address of the AM-310 |
