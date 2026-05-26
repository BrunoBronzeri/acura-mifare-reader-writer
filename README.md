# Mifare Card Toolkit — AM-310 / GIGATMS.NF

A set of three C# console utilities for personalizing, reading, and interpreting
ISO 14443A Mifare Classic 1K cards using the **Acura AM-310** contactless reader
and the **GIGATMS.NF** SDK.

---

## Background

### ISO 14443A and Mifare Classic

ISO 14443A is the international standard for proximity contactless smart cards
operating at 13.56 MHz. Mifare Classic 1K — the card type targeted here — offers
1024 bytes of user memory organized in **16 sectors** (0–15), each containing
**4 blocks** of 16 bytes. The last block of every sector (block 3, the *trailer*)
stores the two 6-byte sector keys (KEY_A and KEY_B) and 3 bytes of access-control
bits that define read/write permissions per block.

Authentication is mandatory before any read or write operation: the reader and the
card perform a 3-pass mutual challenge using the sector key. This hardware-enforced
access control is what allows different keys — and therefore different permission
levels — to coexist within the same card.

### What these tools implement

The three utilities implement a **card lifecycle** around a custom data layout
defined in a regulatory annex (referred to throughout the code as *Anexo I*):

| Phase | Tool | Description |
|-------|------|-------------|
| Personalization | `MifareCardWriter` | Collects operator input, writes structured data to sectors 1 & 2, sets sector keys and access bits |
| Raw inspection | `MifareCardReader` | Dumps all 16 sectors in hex and ASCII, auto-detecting whichever key grants access |
| Structured validation | `MifareCardInterpreter` | Decodes sectors 1 & 2 according to the data layout, verifies CRC-16, and issues an access decision |

### Data layout (*Anexo I*)

Sectors 1 and 2 carry identical content (sector 2 is a backup). Each sector uses
blocks 0–2 for data and block 2 bytes 14–15 for a CRC-16/ARC checksum over the
46 data bytes of the sector.

| Block | Bytes | Field |
|-------|-------|-------|
| 0 | 0–4 | CPF — 11-digit Brazilian tax ID, stored as little-endian 40-bit integer |
| 0 | 5–6 | Issue date — days elapsed since 01/01/2000, little-endian 16-bit |
| 0 | 7–8 | Validity — number of days (9999 = indefinite), little-endian 16-bit |
| 0 | 9 | Version — 8-bit schema version |
| 0 | 10–13 | Siscomex enclosure code — little-endian 32-bit |
| 1 | 0–15 | Reserved (zeroed) |
| 2 | 0–13 | Reserved (zeroed) |
| 2 | 14–15 | CRC-16/ARC of blocks 0 + 1 + bytes 0–13 of block 2 |
| 3 | — | Sector trailer (keys + access bits) |

Sector 0 is never written (manufacturer block protection).

---

## Hardware requirements

- **Reader**: Acura AM-310 contactless reader
- **Interface**: RS-232 serial, 19200 baud 8N1
- **SDK**: GIGATMS.NF (`MifareReader` class), referenced as a DLL in each project
- **Cards**: Mifare Classic 1K, ISO 14443A

---

## Available tools

| File | Purpose |
|------|---------|
| [`MifareCardWriter.cs`](MifareCardWriter.cs) | Writes and personalizes a card |
| [`MifareCardReader.cs`](MifareCardReader.cs) | Full raw dump of all 16 sectors |
| [`MifareCardInterpreter.cs`](MifareCardInterpreter.cs) | Structured read, CRC check, and access decision |

Each file is a self-contained single-file C# console application.
See the individual README for each tool for compilation and usage details.

---

## Common setup

1. Reference the `GIGATMS.NF` assembly in your project (provided with the AM-310 SDK).
2. Connect the AM-310 to a serial port (USB-to-serial adapters are supported).
3. Note the COM port number — each tool will prompt for it on startup.
4. Target **.NET 6+** or **.NET Framework 4.7.2+** (the code is compatible with both).

---

## Key conventions shared across all tools

| Constant | Value | Purpose |
|----------|-------|---------|
| Baud rate | 19200 8N1 | AM-310 default serial settings |
| Device address | `0x00` | Single-reader bus address |
| Read key (sectors 1 & 2) | KEY_A `303030303030` | Set during personalization |
| Write / admin key | KEY_B `FFFFFFFFFFFF` | Retained after personalization |
| Factory key (blank cards) | KEY_B `FFFFFFFFFFFF` | Mifare Classic factory default |
| CRC algorithm | CRC-16/ARC (poly `0xA001`, init `0x0000`) | Data integrity |
