using System;
using System.Text;
using System.Threading;
using GIGATMS.NF;

namespace MifareCardWriter
{
    /// <summary>
    /// Mifare card writer AM-310.
    ///
    /// Block 0 layout (sectors 1 e 2 — identical):
    ///   Bytes  0-4  : CPF (5 bytes BCD packed, 40 bits)
    ///   Bytes  5-6  : Issue date (days from 01/01/2000, little-endian, 16 bits)
    ///   Bytes  7-8  : Validity in days (DDDD, little-endian, 16 bits)
    ///   Byte   9    : Version (8 bits)
    ///   Bytes 10-13 : Enclosure code Siscomex (little-endian, 32 bits)
    ///   Bytes 14-15 : Reserved / not used in block 0
    ///
    /// Block 1 (rel=1): free / null
    /// Block 2 (rel=2, abs=last data): CRC-16 on bytes 14-15, the rest zeroed
    ///   The CRC covers all bytes from blocks 0, 1 and the 14 first from block 2.
    /// Block 3 (rel=3): TRAILER — Overwritten according to setted access bits config.
    /// </summary>
    class Program
    {
        // ── Hardware constants ─────────────────────────────────────────────
        const byte DEVICE_ADDR = 0;
        const int BLOCK_SIZE = 16;
        const int BLOCKS_PER_SECTOR = 4;   // blocls 0-3, where 3 is the trailer
        const int DATA_BLOCKS = 3;    // data blocks: rel 0, 1 e 2

        // Sectors that are gonne be recorded (principal + backup)
        static readonly byte[] TARGET_SECTORS = { 1, 2 };

        // ── Write key — adjust  according to card ──────────────────────
        // By default KEY_B FFFFFFFFFFFF to write
        const string WRITE_KEY_HEX = "FFFFFFFFFFFF";
        static readonly MifareReader.bKeyTypeConstants WRITE_KEY_TYPE =
            (MifareReader.bKeyTypeConstants)0x61; // KEY_B = 0x61

        // Kay to authenticate
        static readonly (string hex, MifareReader.bKeyTypeConstants kt, string label)[] Keys =
        {
            ("FFFFFFFFFFFF", (MifareReader.bKeyTypeConstants)0x60, "KEY_A FFFFFFFFFFFF"),
            ("303030303030", (MifareReader.bKeyTypeConstants)0x60, "KEY_A 303030303030"),
            ("000000000000", (MifareReader.bKeyTypeConstants)0x60, "KEY_A 000000000000"),
            ("FFFFFFFFFFFF", (MifareReader.bKeyTypeConstants)0x61, "KEY_B FFFFFFFFFFFF"),
            ("303030303030", (MifareReader.bKeyTypeConstants)0x61, "KEY_B 303030303030"),
            ("000000000000", (MifareReader.bKeyTypeConstants)0x61, "KEY_B 000000000000"),
        };

        static MifareReader _mf;

        // ══════════════════════════════════════════════════════════════════════
        static void Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            PrintBanner();

            // ── Colects operator data BEFORE opening port ────────────────
            CardData data = AskCardData();
            PrintDataSummary(data);

            Console.Write("\nConfirmar gravação? (S/N): ");
            if (!Console.ReadLine().Trim().Equals("S", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Operação cancelada.");
                Pause();
                return;
            }

            // ── Open Serial port ──────────────────────────────────────────────
            _mf = new MifareReader();
            int comPort = AskComPort();
            _mf.CommPort = (short)comPort;
            _mf.Settings = "19200,N,8,1";
            _mf.InputTimeout = 3000;
            _mf.PortOpen = true;

            if (!_mf.PortOpen)
            {
                Console.WriteLine("[ERRO] Porta não abriu.");
                Pause();
                return;
            }

            _mf.CurrentSlaveAddr = DEVICE_ADDR;
            Console.WriteLine($"[OK] Firmware: {_mf.GetVersion()}");

            _mf.mfAutoMode(false);
            Console.WriteLine("\n[INFO] Aproxime o cartão para gravar... (Q para sair)\n");

            // ── Principal detection loop ─────────────────────────────────────
            while (true)
            {
                if (Console.KeyAvailable && Console.ReadKey(true).Key == ConsoleKey.Q)
                    break;

                short cls = _mf.mfRequest();
                if (cls <= 0) { Thread.Sleep(200); continue; }

                int sn = _mf.mfAnticollision();
                if (sn == 0) { Thread.Sleep(200); continue; }

                short mem = _mf.mfSelectCard(sn);
                Console.WriteLine($"\n CARTÃO : 0x{(uint)sn:X8}");
                Console.WriteLine($" Classe : 0x{cls:X4}  ({_mf.mfCurrentClassStr})");
                Console.WriteLine($" Memória: {mem} kbits");

                bool success = WriteCardData(sn, data);

                _mf.mfHalt();

                if (success)
                {
                    Console.WriteLine("\n╔══════════════════════════════════════╗");
                    Console.WriteLine("║  GRAVAÇÃO CONCLUÍDA COM SUCESSO  ✓   ║");
                    Console.WriteLine("╚══════════════════════════════════════╝");
                }
                else
                {
                    Console.WriteLine("\n╔══════════════════════════════════════╗");
                    Console.WriteLine("║  FALHA NA GRAVAÇÃO — verifique log  ║");
                    Console.WriteLine("╚══════════════════════════════════════╝");
                }

                Console.WriteLine("\n[INFO] Remova o cartão... (Q para sair ou aguarde o próximo)\n");
                Thread.Sleep(3000);
            }

            _mf.mfAutoMode(true);
            try { _mf.PortOpen = false; } catch { }
        }

        // ══════════════════════════════════════════════════════════════════════
        //  RECORD
        // ══════════════════════════════════════════════════════════════════════

        /// <summary>
        /// Record sector 1 e 2 (identical) with provided data.
        /// Return true if both sectors were recorded without errors.
        /// </summary>
        static bool WriteCardData(int cardSN, CardData data)
        {
            // Mount 3 sector data blocks (rel 0, 1 e 2)
            byte[][] blocks = BuildSectorBlocks(data);

            bool allOk = true;

            foreach (byte sector in TARGET_SECTORS)
            {
                Console.WriteLine($"\n┌─ Gravando Setor {sector} ────────────────────────────────────");

                if (!Reactivate(cardSN))
                {
                    Console.WriteLine("│  [ERRO] Falha ao reativar cartão.");
                    Console.WriteLine("└─────────────────────────────────────────────────────────");
                    allOk = false;
                    continue;
                }

                // Find the sector's key (read/write authentication)
                string authKey = null;
                var authKt = WRITE_KEY_TYPE;

                foreach (var (hexKey, kt, lbl) in Keys)
                {
                    var probe = new byte[BLOCK_SIZE];
                    bool ok = _mf.mfReadEx((byte)sector, kt, hexKey, 0,
                                           ref probe, BLOCK_SIZE, 0);
                    if (ok) { authKey = hexKey; authKt = kt; break; }
                    Reactivate(cardSN);
                }

                if (authKey == null)
                {
                    Console.WriteLine("│  [ERRO] Nenhuma chave autenticou o setor.");
                    Console.WriteLine("└─────────────────────────────────────────────────────────");
                    allOk = false;
                    continue;
                }

                // Write blocks rel=0, 1 e 2  (rel=3 is the TRAILER)
                for (byte rel = 0; rel < DATA_BLOCKS; rel++)
                {
                    int abs = sector * BLOCKS_PER_SECTOR + rel;

                    // mfWriteEx: sector, key type, key hex, relative block,
                    //            buffer, buffer size, mode (0=normal)
                    byte[] block = blocks[rel];

                    // bool ok = _mf.mfWriteEx((byte)sector, WRITE_KEY_TYPE, WRITE_KEY_HEX,
                    //                         rel, blocks[rel], BLOCK_SIZE, 0);
                    bool ok = _mf.mfWriteEx((byte)sector, authKt, authKey,
                        rel, blocks[rel], BLOCK_SIZE, 0);

                    if (ok)
                    {
                        Console.WriteLine($"│  Bloco {abs:D2} (rel={rel}): OK  — {ToHex(blocks[rel])}");
                    }
                    else
                    {
                        Console.WriteLine($"│  Bloco {abs:D2} (rel={rel}): ERRO — {_mf.GNetErrorCodeStr()}");
                        allOk = false;
                    }

                    Reactivate(cardSN);
                }

                byte[] trailer = BuildTrailer(
                    "303030303030",
                    0x0,   // C1
                    0x0,   // C2
                    0x0,   // C3
                    0x00,  // GPB
                    "000000000000"
                );

                bool okTrailer = _mf.mfWriteEx((byte)sector, authKt, authKey,
                    3, trailer, BLOCK_SIZE, 0);

                if (okTrailer)
                    Console.WriteLine($"│  Bloco {sector * 4 + 3:D2} (rel=3): OK  — {ToHex(trailer)}");
                else
                {
                    Console.WriteLine($"│  Bloco {sector * 4 + 3:D2} (rel=3): ERRO — {_mf.GNetErrorCodeStr()}");
                    allOk = false;
                }

                Console.WriteLine("└─────────────────────────────────────────────────────────");
            }

            return allOk;
        }

        // ══════════════════════════════════════════════════════════════════════
        //  BLOCKS MOUNTING
        // ══════════════════════════════════════════════════════════════════════

        /// <summary>
        /// Builds 3 data blocks (rel=0,1,2) of a sector.
        /// </summary>
        static byte[][] BuildSectorBlocks(CardData d)
        {
            // ── Block 0 ───────────────────────────────────────────────────────
            var b0 = new byte[BLOCK_SIZE]; // 16 bytes, init with 0x00

            // Bytes 0-4: CPF in BCD packed (5 bytes)
            // string cpfDigits = d.CPF.PadLeft(10, '0'); // 10 dígitos em 5 bytes BCD
            // for (int i = 0; i < 5; i++)
            //     b0[i] = (byte)((NibbleFromChar(cpfDigits[i * 2]) << 4)
            //                   | NibbleFromChar(cpfDigits[i * 2 + 1]));
            ulong cpf = ulong.Parse(d.CPF);
            for (int i = 0; i < 5; i++)
                b0[i] = (byte)((cpf >> (8 * i)) & 0xFF);

            // Bytes 5-6: days from 01/01/2000 (little-endian)
            ushort emissionDays = DaysSince2000(d.EmissionDate);
            b0[5] = (byte)(emissionDays & 0xFF);
            b0[6] = (byte)(emissionDays >> 8);

            // Bytes 7-8: validity in days (little-endian)
            b0[7] = (byte)(d.ValidityDays & 0xFF);
            b0[8] = (byte)(d.ValidityDays >> 8);

            // Byte 9: version
            b0[9] = d.Version;

            // Bytes 10-13: enclosure code Siscomex (little-endian, 32 bits)
            b0[10] = (byte)d.RecintoCode;
            b0[11] = (byte)(d.RecintoCode >> 8);
            b0[12] = (byte)(d.RecintoCode >> 16);
            b0[13] = (byte)(d.RecintoCode >> 24);

            // Bytes 14-15: reserved (0x00)

            // ── Block 1 ───────────────────────────────────────────────────────
            var b1 = new byte[BLOCK_SIZE]; // free / zeroed

            // ── Block 2 ───────────────────────────────────────────────────────
            // CRC-16 of all sector on bytes 14-15; the rest zeroed.
            // "all sector" = blocks 0, 1 and the first 14 bytes of block 2.
            var b2 = new byte[BLOCK_SIZE];

            ushort crc = ComputeSectorCRC(b0, b1, b2);
            b2[14] = (byte)(crc & 0xFF);
            b2[15] = (byte)(crc >> 8);

            return new[] { b0, b1, b2 };
        }

        // ══════════════════════════════════════════════════════════════════════
        //  CRC-16
        // ══════════════════════════════════════════════════════════════════════

        /// <summary>
        /// CRC-16/CCITT-FALSE (plynomial 0x1021, init 0xFFFF, no refin/refout).
        /// Covers: all block 0 bytes (16) + block 1 (16) + 14 first
        /// bytes of block 2 = 46 bytes in total.
        /// The result is written on b2[14..15] (little-endian).
        /// </summary>
        // static ushort ComputeSectorCRC(byte[] b0, byte[] b1, byte[] b2)
        // {
        //     ushort crc = 0xFFFF;

        //     void Feed(byte[] buf, int count)
        //     {
        //         for (int i = 0; i < count; i++)
        //         {
        //             crc ^= (ushort)(buf[i] << 8);
        //             for (int bit = 0; bit < 8; bit++)
        //                 crc = (crc & 0x8000) != 0
        //                     ? (ushort)((crc << 1) ^ 0x1021)
        //                     : (ushort)(crc << 1);
        //         }
        //     }

        //     Feed(b0, BLOCK_SIZE);          // 16 bytes do bloco 0
        //     Feed(b1, BLOCK_SIZE);          // 16 bytes do bloco 1
        //     Feed(b2, BLOCK_SIZE - 2);      // 14 bytes do bloco 2 (sem CRC)

        //     return crc;
        // }

        static ushort ComputeSectorCRC(byte[] b0, byte[] b1, byte[] b2)
        {
            byte[] data = new byte[46];

            Array.Copy(b0, 0, data, 0, 16);
            Array.Copy(b1, 0, data, 16, 16);
            Array.Copy(b2, 0, data, 32, 14); // w/o 2 CRC bytes

            return Crc16Arc(data);
        }

        // ══════════════════════════════════════════════════════════════════════
        //  DATA COLLECTOR FROM OPERATOR
        // ══════════════════════════════════════════════════════════════════════

        static CardData AskCardData()
        {
            Console.WriteLine("╔══════════════════════════════════════════════════════╗");
            Console.WriteLine("║         Informe os dados para gravação               ║");
            Console.WriteLine("╚══════════════════════════════════════════════════════╝\n");

            // CPF
            string cpf;
            while (true)
            {
                Console.Write("CPF (somente números, 11 dígitos): ");
                cpf = (Console.ReadLine() ?? "").Trim().Replace(".", "").Replace("-", "");
                if (cpf.Length == 11 && IsAllDigits(cpf)) break;
                Console.WriteLine("  [!] CPF inválido. Digite exatamente 11 dígitos numéricos.\n");
            }

            // Issue date
            DateTime emissionDate;
            while (true)
            {
                Console.Write("Data de emissão (DD/MM/AAAA) [Enter = hoje]: ");
                string raw = (Console.ReadLine() ?? "").Trim();
                if (raw == "")
                {
                    emissionDate = DateTime.Today;
                    break;
                }
                if (DateTime.TryParseExact(raw, "dd/MM/yyyy",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out emissionDate)) break;
                Console.WriteLine("  [!] Data inválida. Use o formato DD/MM/AAAA.\n");
            }

            // Validity
            ushort validityDays;
            while (true)
            {
                Console.Write("Validade em dias (0-9999) [Enter = 9999 conforme norma]: ");
                string raw = (Console.ReadLine() ?? "").Trim();
                if (raw == "") { validityDays = 9999; break; }
                if (ushort.TryParse(raw, out validityDays) && validityDays <= 9999) break;
                Console.WriteLine("  [!] Valor inválido. Digite um número entre 0 e 9999.\n");
            }

            // Version
            byte version;
            while (true)
            {
                Console.Write("Versão (0-255) [Enter = 1]: ");
                string raw = (Console.ReadLine() ?? "").Trim();
                if (raw == "") { version = 1; break; }
                if (byte.TryParse(raw, out version)) break;
                Console.WriteLine("  [!] Valor inválido. Digite um número entre 0 e 255.\n");
            }

            // Enclosure code Siscomex
            uint recintoCode;
            while (true)
            {
                Console.Write("Código do recinto Siscomex (numérico, 32 bits): ");
                string raw = (Console.ReadLine() ?? "").Trim();
                if (uint.TryParse(raw, out recintoCode)) break;
                Console.WriteLine("  [!] Valor inválido. Digite um número inteiro sem sinal (0-4294967295).\n");
            }

            return new CardData
            {
                CPF = cpf,
                EmissionDate = emissionDate,
                ValidityDays = validityDays,
                Version = version,
                RecintoCode = recintoCode
            };
        }

        static void PrintDataSummary(CardData d)
        {
            Console.WriteLine("\n┌─ Resumo dos dados a gravar ─────────────────────────────");
            Console.WriteLine($"│  CPF            : {FormatCPF(d.CPF)}");
            Console.WriteLine($"│  Emissão        : {d.EmissionDate:dd/MM/yyyy}  (dia {DaysSince2000(d.EmissionDate)} desde 01/01/2000)");
            Console.WriteLine($"│  Validade        : {d.ValidityDays} dias");
            Console.WriteLine($"│  Versão          : {d.Version}");
            Console.WriteLine($"│  Recinto Siscomex: {d.RecintoCode}");

            // Preview bytes from block 0
            var blocks = BuildSectorBlocks(d);
            Console.WriteLine($"│  Bloco 0 (HEX)  : {ToHex(blocks[0])}");
            Console.WriteLine($"│  CRC-16          : {ToHex(new[] { blocks[2][14], blocks[2][15] })}");
            Console.WriteLine("└─────────────────────────────────────────────────────────");
        }

        // ══════════════════════════════════════════════════════════════════════
        //  UTILS
        // ══════════════════════════════════════════════════════════════════════

        static bool Reactivate(int cardSN)
        {
            short cls = _mf.mfRequest();
            if (cls <= 0) cls = _mf.mfRequestAll();
            if (cls <= 0) return false;
            int sn = _mf.mfAnticollision();
            if (sn == 0) return false;
            return _mf.mfSelectCard(sn) > 0;
        }

        /// <summary>Calculate days since 01/01/2000 to now.</summary>
        static ushort DaysSince2000(DateTime date)
        {
            var origin = new DateTime(2000, 1, 1);
            int days = (int)(date.Date - origin).TotalDays;
            if (days < 0) days = 0;
            if (days > 65535) days = 65535;
            return (ushort)days;
        }

        // static byte NibbleFromChar(char c) => (byte)(c - '0');

        static bool IsAllDigits(string s)
        {
            foreach (char c in s) if (c < '0' || c > '9') return false;
            return true;
        }

        static string FormatCPF(string cpf)
        {
            if (cpf.Length != 11) return cpf;
            return string.Format("{0}.{1}.{2}-{3}",
                                cpf.Substring(0, 3),
                                cpf.Substring(3, 3),
                                cpf.Substring(6, 3),
                                cpf.Substring(9, 2));
        }

        static string ToHex(byte[] d)
        {
            var sb = new StringBuilder(d.Length * 2);
            foreach (byte b in d) sb.AppendFormat("{0:X2}", b);
            return sb.ToString();
        }

        static byte[] HexToBytes(string hex)
        {
            byte[] bytes = new byte[hex.Length / 2];

            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);

            return bytes;
        }

        static byte[] BuildTrailer(string keyA, byte c1, byte c2, byte c3, byte gpb, string keyB)
        {
            byte[] trailer = new byte[16];

            Array.Copy(HexToBytes(keyA), 0, trailer, 0, 6);

            byte[] access = BuildAccessBits(c1, c2, c3);

            trailer[6] = access[0];
            trailer[7] = access[1];
            trailer[8] = access[2];
            trailer[9] = gpb;

            Array.Copy(HexToBytes(keyB), 0, trailer, 10, 6);

            return trailer;
        }

        static byte[] BuildAccessBits(byte c1, byte c2, byte c3)
        {
            byte b6 = (byte)(
                (((~c2) & 0x0F) << 4) |
                 ((~c1) & 0x0F));

            byte b7 = (byte)(
                ((c1 & 0x0F) << 4) |
                (((~c3) & 0x07)));

            byte b8 = (byte)(
                ((c3 & 0x0F) << 4) |
                 (c2 & 0x0F));

            b8 |= 0x80;

            return new byte[] { b6, b7, b8 };
        }

        static ushort Crc16Arc(byte[] data)
        {
            ushort crc = 0x0000;

            foreach (byte b in data)
            {
                crc ^= b;

                for (int i = 0; i < 8; i++)
                {
                    if ((crc & 1) != 0)
                        crc = (ushort)((crc >> 1) ^ 0xA001);
                    else
                        crc >>= 1;
                }
            }

            return crc;
        }

        static int AskComPort()
        {
            Console.Write("\nPorta COM: ");
            if (int.TryParse(Console.ReadLine(), out int p) && p > 0) return p;
            return 1;
        }

        static void PrintBanner()
        {
            Console.WriteLine("╔══════════════════════════════════════════════════════╗");
            Console.WriteLine("║  Gravador Mifare AM-310  —  GIGATMS.NF.MifareReader  ║");
            Console.WriteLine("╚══════════════════════════════════════════════════════╝\n");
        }

        static void Pause() { Console.WriteLine("Pressione qualquer tecla..."); Console.ReadKey(); }
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  DATA MODEL
    // ══════════════════════════════════════════════════════════════════════════

    class CardData
    {
        /// <summary>11 numeric digits.</summary>
        public string CPF { get; set; }

        /// <summary>Card's issue date.</summary>
        public DateTime EmissionDate { get; set; }

        /// <summary>Validity in days (0-9999). Std value: 9999.</summary>
        public ushort ValidityDays { get; set; } = 9999;

        /// <summary>Version (8 bits).</summary>
        public byte Version { get; set; } = 1;

        /// <summary>Enclosure code in Siscomex (32 bits).</summary>
        public uint RecintoCode { get; set; }
    }
}
