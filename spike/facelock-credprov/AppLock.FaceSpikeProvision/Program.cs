using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace AppLock.FaceSpikeProvision;

// Test helper for the Face Lock spike.
// Stores the Windows password encrypted with the machine key (DPAPI LocalMachine) so the
// SYSTEM service can use it after a face match. Remove it with --remove.
internal static class Program
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AppLock.FaceSpike.v1");

    private static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AppLock", "FaceSpike");

    private static string PassFile => Path.Combine(Dir, "pass.bin");

    private static int Main(string[] args)
    {
        Console.Title = "Face Lock spike - password for the test tile";

        if (args.Contains("--status", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine(File.Exists(PassFile) ? "stored" : "not stored");
            return 0;
        }

        if (args.Contains("--remove", StringComparer.OrdinalIgnoreCase))
        {
            if (File.Exists(PassFile))
            {
                try
                {
                    byte[] zeros = new byte[new FileInfo(PassFile).Length];
                    File.WriteAllBytes(PassFile, zeros);
                    File.Delete(PassFile);
                }
                catch (Exception ex) { Console.Error.WriteLine("Could not remove: " + ex.Message); return 1; }
            }
            Console.WriteLine("removed");
            return 0;
        }

        if (!IsAdmin()) return Elevate(args);
        return Store();
    }

    private static int Store()
    {
        Console.WriteLine("Face Lock spike - test only");
        Console.WriteLine("This stores your Windows password on this PC, encrypted with the machine key.");
        Console.WriteLine("Only the SYSTEM service can read it. Remove it later with: --remove");
        Console.WriteLine();

        string user = Environment.UserName;
        Console.Write($"Windows user name [{user}]: ");
        string? typed = Console.ReadLine();
        if (!string.IsNullOrWhiteSpace(typed)) user = typed.Trim();

        string first = ReadPassword("Windows password: ");
        string second = ReadPassword("Type it again: ");
        if (first.Length == 0) { Console.Error.WriteLine("Empty password. Nothing stored."); return 2; }
        if (first != second) { Console.Error.WriteLine("The two passwords are different. Nothing stored."); return 2; }

        Directory.CreateDirectory(Dir);
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(new { user, password = first });
        byte[] sealedBytes;
        try
        {
            sealedBytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.LocalMachine);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }

        File.WriteAllBytes(PassFile, sealedBytes);
        CryptographicOperations.ZeroMemory(sealedBytes);

        Console.WriteLine();
        Console.WriteLine("Stored for user " + user + ".");
        Console.WriteLine(PassFile);
        Console.WriteLine("Lock the PC and click the Face Lock spike tile to test.");
        return 0;
    }

    private static string ReadPassword(string prompt)
    {
        Console.Write(prompt);
        var text = new StringBuilder();
        for (;;)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); return text.ToString(); }
            if (key.Key == ConsoleKey.Backspace)
            {
                if (text.Length > 0) text.Length--;
                continue;
            }
            if (!char.IsControl(key.KeyChar)) text.Append(key.KeyChar);
        }
    }

    private static int Elevate(string[] args)
    {
        try
        {
            var info = new ProcessStartInfo(Environment.ProcessPath ?? "AppLock.FaceSpikeProvision.exe")
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            foreach (string a in args) info.ArgumentList.Add(a);
            Process.Start(info);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Administrator rights are required: " + ex.Message);
            return 1;
        }
    }

    private static bool IsAdmin()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
