using System;
using System.Text;
using System.Threading;
using GIGATMS.NF;

namespace MifareCardReader
{
  class Program
  {
    const byte DEVICE_ADDR = 0;
    const int BLOCK_SIZE = 16;
    const int SECTORS_1K = 16;
    const int BLOCKS_PER_SECTOR = 4;

    static readonly MifareReader.bKeyTypeConstants KEY_A =
        (MifareReader.bKeyTypeConstants)0x60;
    static readonly MifareReader.bKeyTypeConstants KEY_B =
        (MifareReader.bKeyTypeConstants)0x61;

    // Keys in priority order
    static readonly (string hex, MifareReader.bKeyTypeConstants kt, string label)[] Keys = {
            ("FFFFFFFFFFFF", (MifareReader.bKeyTypeConstants)0x60, "KEY_A FFFFFFFFFFFF"),
            ("303030303030", (MifareReader.bKeyTypeConstants)0x60, "KEY_A 303030303030"),
            ("000000000000", (MifareReader.bKeyTypeConstants)0x60, "KEY_A 000000000000"),
            ("FFFFFFFFFFFF", (MifareReader.bKeyTypeConstants)0x61, "KEY_B FFFFFFFFFFFF"),
            ("303030303030", (MifareReader.bKeyTypeConstants)0x61, "KEY_B 303030303030"),
            ("000000000000", (MifareReader.bKeyTypeConstants)0x61, "KEY_B 000000000000"),
        };

    static MifareReader _mf;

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

      if (!_mf.PortOpen) { Console.WriteLine("[ERRO] Porta não abriu."); Pause(); return; }
      _mf.CurrentSlaveAddr = DEVICE_ADDR;
      /*if (_mf.Polling(DEVICE_ADDR) <= 0) { Console.WriteLine("[ERRO] Sem resposta."); Pause(); return; }*/
      Console.WriteLine($"[OK] Firmware: {_mf.GetVersion()}");

      _mf.mfAutoMode(false);
      Console.WriteLine("[INFO] Aproxime o cartão... (Q para sair)\n");

      while (true)
      {
        if (Console.KeyAvailable && Console.ReadKey(true).Key == ConsoleKey.Q) break;

        short cls = _mf.mfRequest();
        if (cls <= 0) { Thread.Sleep(200); continue; }

        int sn = _mf.mfAnticollision();
        if (sn == 0) { Thread.Sleep(200); continue; }

        short mem = _mf.mfSelectCard(sn);
        Console.WriteLine($" CARTÃO : 0x{(uint)sn:X8}");
        Console.WriteLine($" Classe : 0x{cls:X4}  ({_mf.mfCurrentClassStr})");
        Console.WriteLine($" Memória: {mem} kbits\n");

        ReadAllSectors(sn, SECTORS_1K);

        _mf.mfHalt();
        Console.WriteLine("\n[INFO] Remova o cartão...\n");
        Thread.Sleep(2500);
      }

      _mf.mfAutoMode(true);
      try { _mf.PortOpen = false; } catch { }
    }

    static void ReadAllSectors(int cardSN, int totalSectors)
    {
      for (int sector = 0; sector < totalSectors; sector++)
      {
        Console.WriteLine($"┌─ Setor {sector:D2} ─────────────────────────────────────────────");

        if (!Reactivate(cardSN))
        {
          Console.WriteLine("│  [!] Falha ao reativar cartão.");
          Console.WriteLine("└─────────────────────────────────────────────────────────");
          break;
        }

        // Discovers the key of the sector using mfReadEx with relative block 0
        // mfReadEx authenticate + reads in a single op.
        string foundKey = null;
        var foundKt = KEY_A;
        string foundLabel = "";
        var trialBuf = new byte[BLOCK_SIZE];

        foreach (var (hexKey, kt, lbl) in Keys)
        {
          bool ok = _mf.mfReadEx((byte)sector, kt, hexKey,
                                 0,           // block 0 RELATIVE
                                 ref trialBuf, BLOCK_SIZE, 0);
          if (ok)
          {
            foundKey = hexKey;
            foundKt = kt;
            foundLabel = lbl;
            break;
          }
          Reactivate(cardSN);
        }

        if (foundKey == null)
        {
          Console.WriteLine("│  [!] Nenhuma chave funcionou.");
          Console.WriteLine("└─────────────────────────────────────────────────────────");
          continue;
        }

        Console.WriteLine($"│  Chave : {foundLabel}");

        // Reads the 4 blocks with sector RELATIVE number (0,1,2,3)
        // The absolute block is calculated only while displaying
        for (byte relBlock = 0; relBlock < BLOCKS_PER_SECTOR; relBlock++)
        {
          int absBlock = sector * BLOCKS_PER_SECTOR + relBlock;
          var buf = new byte[BLOCK_SIZE];

          // Relative block 0 has been read in card key discovering — reuses
          bool ok = (relBlock == 0)
              ? true
              : _mf.mfReadEx((byte)sector, foundKt, foundKey,
                             relBlock, ref buf, BLOCK_SIZE, 0);

          if (relBlock == 0) buf = trialBuf;

          string label = "";
          if (relBlock == BLOCKS_PER_SECTOR - 1) label = " [TRAILER]";
          else if (sector == 0 && relBlock == 0) label = " [FABRICANTE]";

          if (ok)
          {
            Console.WriteLine($"│  Bloco {absBlock:D2} (rel={relBlock}){label}");
            // keys cannot be read, so the used key is manually added in TRAILER block
            if (relBlock == 3) { Array.Copy(HexToBytes(foundKey), 0, buf, 0, 6); }
            Console.WriteLine($"│    HEX  : {ToHex(buf)}");
            Console.WriteLine($"│    ASCII: {ToAscii(buf)}");
          }
          else
          {
            Console.WriteLine($"│  Bloco {absBlock:D2} (rel={relBlock}){label}: [ERRO — {_mf.GNetErrorCodeStr()}]");
          }
        }

        Console.WriteLine("└─────────────────────────────────────────────────────────");
      }
    }

    static bool Reactivate(int cardSN)
    {
      short cls = _mf.mfRequest();
      if (cls <= 0) cls = _mf.mfRequestAll();
      if (cls <= 0) return false;
      int sn = _mf.mfAnticollision();
      if (sn == 0) return false;
      return _mf.mfSelectCard(sn) > 0;
    }

    static string ToHex(byte[] d)
    {
      var sb = new StringBuilder(d.Length * 2);
      foreach (byte b in d) sb.AppendFormat("{0:X2}", b);
      return sb.ToString();
    }

    static byte[] HexToBytes(string hex)
    {
      if (hex.Length % 2 != 0)
        throw new ArgumentException("Hex string inválida.");

      byte[] bytes = new byte[hex.Length / 2];

      for (int i = 0; i < bytes.Length; i++)
        bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);

      return bytes;
    }

    static string ToAscii(byte[] d)
    {
      var sb = new StringBuilder(d.Length);
      foreach (byte b in d) sb.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
      return sb.ToString();
    }

    static int AskComPort()
    {
      Console.Write("Porta COM: ");
      if (int.TryParse(Console.ReadLine(), out int p) && p > 0) return p;
      return 1;
    }

    static void PrintBanner()
    {
      Console.WriteLine("╔══════════════════════════════════════════════════════╗");
      Console.WriteLine("║  Leitor Mifare AM-310  —  GIGATMS.NF.MifareReader    ║");
      Console.WriteLine("╚══════════════════════════════════════════════════════╝\n");
    }

    static void Pause() { Console.WriteLine("Pressione qualquer tecla..."); Console.ReadKey(); }
  }
}
