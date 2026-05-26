using System;
using System.Text;
using System.Threading;
using GIGATMS.NF;

namespace MifareCardReader
{
  // ── Decoded card data ─────────────────────────────────────────
  class CardData
  {
    public string CPF { get; set; }
    public DateTime DataEmissao { get; set; }
    public int Validade { get; set; }   // dias
    public int Versao { get; set; }
    public long RecintoEmissor { get; set; }
    public ushort CRCLido { get; set; }
    public ushort CRCCalculado { get; set; }
    public bool CRCOk => CRCLido == CRCCalculado;
    public DateTime DataExpiracao => DataEmissao.AddDays(Validade);
    public bool Expirado => DateTime.Today > DataExpiracao;

    // Block 0 raw (16 bytes) and block 2 raw (16 bytes) to CRC
    public byte[] Bloco0Raw { get; set; }
    public byte[] Bloco1Raw { get; set; }
    public byte[] Bloco2Raw { get; set; }
  }

  class Program
  {
    const byte DEVICE_ADDR = 0;
    const int BLOCK_SIZE = 16;
    const int SECTORS_1K = 16;
    const int BLOCKS_PER_SECTOR = 4;

    static readonly DateTime EPOCH = new(2000, 1, 1);

    static readonly MifareReader.bKeyTypeConstants KEY_A =
        (MifareReader.bKeyTypeConstants)0x60;
    static readonly MifareReader.bKeyTypeConstants KEY_B =
        (MifareReader.bKeyTypeConstants)0x61;

    static readonly (string hex, MifareReader.bKeyTypeConstants kt, string label)[] Keys = {
            ("FFFFFFFFFFFF", (MifareReader.bKeyTypeConstants)0x60, "KEY_A FFFFFFFFFFFF"),
            ("303030303030", (MifareReader.bKeyTypeConstants)0x60, "KEY_A 303030303030"),
            ("000000000000", (MifareReader.bKeyTypeConstants)0x60, "KEY_A 000000000000"),
            ("FFFFFFFFFFFF", (MifareReader.bKeyTypeConstants)0x61, "KEY_B FFFFFFFFFFFF"),
            ("303030303030", (MifareReader.bKeyTypeConstants)0x61, "KEY_B 303030303030"),
            ("000000000000", (MifareReader.bKeyTypeConstants)0x61, "KEY_B 000000000000"),
        };

    static MifareReader _mf;

    // Simulate cancelled CPFs
    static readonly System.Collections.Generic.HashSet<string> CancelledCPFs =
        new System.Collections.Generic.HashSet<string>
        {
          // E.g.: "12345678900"
        };

    // ─────────────────────────────────────────────────────────────────────
    static void Main(string[] args)
    {
      Console.OutputEncoding = Encoding.UTF8;
      PrintBanner();

      _mf = new MifareReader();
      int comPort = AskComPort();
      _mf.CommPort = (short)comPort;
      _mf.Settings = "19200,N,8,1";
      _mf.InputTimeout = 3000;
      _mf.PortOpen = true;

      if (!_mf.PortOpen) { Err("Porta não abriu."); Pause(); return; }
      _mf.CurrentSlaveAddr = DEVICE_ADDR;
      /*if (_mf.Polling(DEVICE_ADDR) <= 0) { Err("Dispositivo não responde."); Pause(); return; }*/
      Console.WriteLine($"[OK] AM-310  Firmware: {_mf.GetVersion()}\n");

      _mf.mfAutoMode(false);
      Console.WriteLine("Aguardando cartão... (Q para sair)\n");

      while (true)
      {
        if (Console.KeyAvailable && Console.ReadKey(true).Key == ConsoleKey.Q) break;

        short cls = _mf.mfRequest();
        if (cls <= 0) { Thread.Sleep(200); continue; }

        int sn = _mf.mfAnticollision();
        if (sn == 0) { Thread.Sleep(200); continue; }

        _mf.mfSelectCard(sn);
        Console.WriteLine($"╔══ CARTÃO DETECTADO  SN: 0x{(uint)sn:X8} ══════════════════════╗");

        // Read sectors 1 e 2 (data + backup)
        byte[][] sector1 = ReadSectorBlocks(sn, 1);
        byte[][] sector2 = ReadSectorBlocks(sn, 2);

        if (sector1 == null && sector2 == null)
        {
          Err("Não foi possível ler os dados do cartão.");
        }
        else
        {
          // Uses sector 1 as primary; if fails, uses sector 2 (backup)
          byte[][] data = sector1 ?? sector2;
          bool usingBackup = (sector1 == null);
          if (usingBackup) Warn("Usando dados do setor backup (setor 2).");

          CardData card = ParseCardData(data);
          PrintCardData(card, usingBackup);
          PrintAccessDecision(card);

          // Optional: show sectors dump raw to diagnostic
          if (args.Length > 0 && args[0] == "--raw")
            PrintRawSectors(sn);
        }

        Console.WriteLine("╚══════════════════════════════════════════════════════════╝\n");
        _mf.mfHalt();
        Console.WriteLine("Remova o cartão para nova leitura...\n");
        Thread.Sleep(2500);
      }

      _mf.mfAutoMode(true);
      try { _mf.PortOpen = false; } catch { }
    }

    // ── Read 3 data blocks of a sector (ignore block 3 = trailer) ──
    // Return array [block0, block1, block2] or null if fails
    static byte[][] ReadSectorBlocks(int cardSN, int sector)
    {
      var blocks = new byte[3][];

      for (byte relBlock = 0; relBlock < 3; relBlock++)
      {
        if (!Reactivate(cardSN)) return null;

        var buf = new byte[BLOCK_SIZE];
        bool ok = _mf.mfReadEx((byte)sector, KEY_A, "303030303030",
                                relBlock, ref buf, BLOCK_SIZE, 0);

        // Try other keys if main fail
        if (!ok)
        {
          foreach (var (hexKey, kt, _) in Keys)
          {
            Reactivate(cardSN);
            buf = new byte[BLOCK_SIZE];
            ok = _mf.mfReadEx((byte)sector, kt, hexKey,
                               relBlock, ref buf, BLOCK_SIZE, 0);
            if (ok) break;
          }
        }

        if (!ok) return null;
        blocks[relBlock] = buf;
      }

      return blocks;
    }

    // ── Decode data regarding standardization ─────────────────────────────
    // Block 0:
    //   bytes  0-4  : CPF (40 bits, BCD or full little-endian)
    //   bytes  5-6  : Issue Date (days from 01/01/2000, little-endian)
    //   bytes  7-8  : Validity (number of days, little-endian)
    //   byte   9    : Version
    //   bytes 10-13 : Enclosure code Siscomex (32 bits, little-endian)
    //   bytes 14-15 : (not used block 0)
    // Block 2:
    //   bytes 14-15 : CRC-16 of all sector
    static CardData ParseCardData(byte[][] blocks)
    {
      byte[] b0 = blocks[0];
      byte[] b1 = blocks[1];
      byte[] b2 = blocks[2];

      // CPF: 5 bytes = 40 bits, little-endian → number from 0 to 99.999.999.999
      // long cpfNum = 0;
      // for (int i = 0; i < 5; i++)
      //   cpfNum = (cpfNum << 8) | b0[i];
      // string cpf = cpfNum.ToString("D11"); // 11 digits with leading zeros
      long cpfNum = ((long)b0[0])
        | ((long)b0[1] << 8)
        | ((long)b0[2] << 16)
        | ((long)b0[3] << 24)
        | ((long)b0[4] << 32);
      string cpf = cpfNum.ToString("D11"); // 11 digits with leading zeros

      // Issue Date: 2 bytes little-endian = days from 01/01/2000
      int diasEmissao = b0[5] | (b0[6] << 8);
      DateTime dataEmissao = EPOCH.AddDays(diasEmissao);

      // Validity: 2 bytes little-endian = number of days
      int validade = b0[7] | (b0[8] << 8);

      // Version: 1 byte
      int versao = b0[9];

      // Enclosure: 4 bytes little-endian
      long recinto = ((long)b0[10])
       | ((long)b0[11] << 8)
       | ((long)b0[12] << 16)
       | ((long)b0[13] << 24);

      // CRC: last 2 bytes of block 2 (bytes 14 and 15)
      ushort crcLido = (ushort)(b2[14] | (b2[15] << 8));

      // Calculates CRC over all sector bytes except the 2 CRC bytes
      // = block0 (16) + block1 (16) + block2 bytes 0-13 (14) = 46 bytes
      byte[] crcData = new byte[46];
      Array.Copy(b0, 0, crcData, 0, 16);
      Array.Copy(b1, 0, crcData, 16, 16);
      Array.Copy(b2, 0, crcData, 32, 14);
      ushort crcCalc = Crc16Arc(crcData);

      return new CardData
      {
        CPF = cpf,
        DataEmissao = dataEmissao,
        Validade = validade,
        Versao = versao,
        RecintoEmissor = recinto,
        CRCLido = crcLido,
        CRCCalculado = crcCalc,
        Bloco0Raw = b0,
        Bloco1Raw = b1,
        Bloco2Raw = b2,
      };
    }

    // ── Displays decoded data ─────────────────────────────────────────
    static void PrintCardData(CardData c, bool backup)
    {
      Console.WriteLine("║");
      Console.WriteLine($"║  CPF            : {FormatCPF(c.CPF)}");
      Console.WriteLine($"║  Data Emissão   : {c.DataEmissao:dd/MM/yyyy}");
      Console.WriteLine($"║  Validade       : {(c.Validade == 9999 ? "Indeterminada (9999)" : c.Validade + " dias")}");
      Console.WriteLine($"║  Expira em      : {c.DataExpiracao:dd/MM/yyyy}{(c.Expirado ? "  ⚠ EXPIRADO" : "")}");
      Console.WriteLine($"║  Versão         : {c.Versao}");
      Console.WriteLine($"║  Recinto Emissor: {c.RecintoEmissor}");
      Console.WriteLine($"║  CRC Setor      : {(c.CRCOk ? "✓ OK" : $"✗ INVÁLIDO  (lido=0x{c.CRCLido:X4}  calc=0x{c.CRCCalculado:X4})")}");
      if (backup) Console.WriteLine("║  ⚠ Dados lidos do setor BACKUP (setor 2)");
      Console.WriteLine("║");

      // Block 0 raw to double-check
      Console.WriteLine($"║  [Bloco 0 raw]: {ToHex(c.Bloco0Raw)}");
      Console.WriteLine($"║  [Bloco 1 raw]: {ToHex(c.Bloco1Raw)}");
      Console.WriteLine($"║  [Bloco 2 raw]: {ToHex(c.Bloco2Raw)}");
      Console.WriteLine("║");
    }

    // ── Access decision according to standard rules ────────────────────────
    static void PrintAccessDecision(CardData card)
    {
      Console.WriteLine("║  ── DECISÃO DE ACESSO ──────────────────────────────────");

      // Rule 1: invalid CRC = corrupted card
      if (!card.CRCOk)
      {
        DenyAccess("CRC inválido — dados do cartão corrompidos.");
        return;
      }

      // Rule 2: canceled card
      if (IsCancelled(card.CPF))
      {
        DenyAccess($"Cartão CANCELADO para CPF {FormatCPF(card.CPF)}.");
        return;
      }

      // Rule 3: expired validity
      // Issue Date + validity must be > current date
      if (card.Expirado)
      {
        DenyAccess($"Cartão EXPIRADO em {card.DataExpiracao:dd/MM/yyyy}.");
        return;
      }

      AllowAccess($"Válido até {card.DataExpiracao:dd/MM/yyyy}.");
    }

    static bool IsCancelled(string cpf) => CancelledCPFs.Contains(cpf);

    static void AllowAccess(string motivo)
    {
      Console.ForegroundColor = ConsoleColor.Green;
      Console.WriteLine($"║  ✓ ACESSO PERMITIDO — {motivo}");
      Console.ResetColor();
    }

    static void DenyAccess(string motivo)
    {
      Console.ForegroundColor = ConsoleColor.Red;
      Console.WriteLine($"║  ✗ ACESSO NEGADO — {motivo}");
      Console.ResetColor();
    }

    // ── Dump raw of all sectors (mode --raw) ─────────────────────────
    static void PrintRawSectors(int cardSN)
    {
      Console.WriteLine("\n── RAW DUMP ──────────────────────────────────────────────");
      for (int sector = 0; sector < SECTORS_1K; sector++)
      {
        Console.WriteLine($"+Setor {sector:D2}");
        for (byte rel = 0; rel < BLOCKS_PER_SECTOR; rel++)
        {
          if (!Reactivate(cardSN)) break;
          byte[] buf = null;
          foreach (var (hexKey, kt, _) in Keys)
          {
            var tmp = new byte[BLOCK_SIZE];
            Reactivate(cardSN);
            if (_mf.mfReadEx((byte)sector, kt, hexKey, rel, ref tmp, BLOCK_SIZE, 0))
            { buf = tmp; break; }
          }
          int abs = sector * BLOCKS_PER_SECTOR + rel;
          Console.WriteLine(buf != null
              ? $"  Bloco {abs:D2} (rel={rel}): {ToHex(buf)}  {ToAscii(buf)}"
              : $"  Bloco {abs:D2} (rel={rel}): [sem acesso]");
        }
      }
    }

    // ── CRC-16 (same algorithm GNetPlus: polynomial 0xA001) ───────────────
    // static ushort CRC16(byte[] data)
    // {
    //   ushort crc = 0xFFFF;
    //   foreach (byte b in data)
    //   {
    //     crc ^= b;
    //     for (int i = 0; i < 8; i++)
    //       crc = (crc & 1) == 1
    //           ? (ushort)((crc >> 1) ^ 0xA001)
    //           : (ushort)(crc >> 1);
    //   }
    //   return crc;
    // }

    // ── CRC-A (Standard ISO 14443A) ───────────────
    // static ushort CrcA(byte[] data)
    // {
    //   ushort crc = 0x6363;

    //   foreach (byte b in data)
    //   {
    //     crc ^= b;

    //     for (int i = 0; i < 8; i++)
    //     {
    //       if ((crc & 0x0001) != 0)
    //         crc = (ushort)((crc >> 1) ^ 0x8408);
    //       else
    //         crc >>= 1;
    //     }
    //   }

    //   return crc;
    // }

    // ── CRC-16/ARC (aka CRC-IBM) ───────────────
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

    // ── Helpers ───────────────────────────────────────────────────────────
    static bool Reactivate(int cardSN)
    {
      short cls = _mf.mfRequest();
      if (cls <= 0) cls = _mf.mfRequestAll();
      if (cls <= 0) return false;
      int sn = _mf.mfAnticollision();
      if (sn == 0) return false;
      return _mf.mfSelectCard(sn) > 0;
    }

    static string FormatCPF(string cpf)
    {
      if (cpf.Length != 11) return cpf;
      return $"{cpf.Substring(0, 3)}.{cpf.Substring(3, 3)}.{cpf.Substring(6, 3)}-{cpf.Substring(9, 2)}";
    }

    static string ToHex(byte[] d)
    {
      var sb = new StringBuilder(d.Length * 2);
      foreach (byte b in d) sb.AppendFormat("{0:X2}", b);
      return sb.ToString();
    }

    static string ToAscii(byte[] d)
    {
      var sb = new StringBuilder(d.Length);
      foreach (byte b in d) sb.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
      return sb.ToString();
    }

    static void Err(string msg)
    {
      Console.ForegroundColor = ConsoleColor.Red;
      Console.WriteLine($"[ERRO] {msg}");
      Console.ResetColor();
    }

    static void Warn(string msg)
    {
      Console.ForegroundColor = ConsoleColor.Yellow;
      Console.WriteLine($"[AVISO] {msg}");
      Console.ResetColor();
    }

    static int AskComPort()
    {
      Console.Write("Porta COM: ");
      if (int.TryParse(Console.ReadLine(), out int p) && p > 0) return p;
      return 1;
    }

    static void PrintBanner()
    {
      Console.WriteLine("╔══════════════════════════════════════════════════════════╗");
      Console.WriteLine("║  Leitor de Crachá  —  AM-310  /  GIGATMS.NF.MifareReader ║");
      Console.WriteLine("╚══════════════════════════════════════════════════════════╝\n");
    }

    static void Pause() { Console.WriteLine("Pressione qualquer tecla..."); Console.ReadKey(); }
  }
}
