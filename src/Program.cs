using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Ilha Dinâmica")]
[assembly: AssemblyProduct("Ilha Dinâmica")]
[assembly: AssemblyDescription("Dynamic Island para Windows")]
[assembly: AssemblyVersion("1.10.1.0")]
[assembly: AssemblyFileVersion("1.10.1.0")]

namespace IlhaDinamica
{
    // O mesmo .exe é instalador, programa e desinstalador:
    //   rodar de qualquer lugar        -> pergunta e instala em %LOCALAPPDATA%\Programs\IlhaDinamica
    //   rodar da pasta instalada       -> é a ilha
    //   --desinstalar                  -> remove tudo (também chamado por Configurações > Apps)
    //   --portatil                     -> roda sem instalar (para testar)
    static class Program
    {
        public const string Nome = "IlhaDinamica";
        public const string NomeBonito = "Ilha Dinâmica";
        public const string Versao = "1.10.1";
        const string Mutex_ = @"Local\IlhaDinamica.Instancia";
        const string EvSair = @"Local\IlhaDinamica.Sair";
        const string EvMostrar = @"Local\IlhaDinamica.Mostrar";
        const string ChaveDesinstalar = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\IlhaDinamica";

        static readonly string Pasta = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "IlhaDinamica");
        static readonly string ExeInstalado = Path.Combine(Pasta, "IlhaDinamica.exe");

        public static bool Instalada
        {
            get { return string.Equals(Path.GetFullPath(Application.ExecutablePath), Path.GetFullPath(ExeInstalado), StringComparison.OrdinalIgnoreCase); }
        }

        [STAThread]
        static void Main(string[] args)
        {
            try { N.SetProcessDpiAwarenessContext((IntPtr)(-4)); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            int ir = Array.IndexOf(args, "--retratos");
            if (ir >= 0 && ir + 1 < args.Length) { using (var f = new Ilha(false, false)) f.Retratos(args[ir + 1]); return; }
            if (args.Contains("--desinstalar")) { Desinstalar(args.Contains("--silencioso")); return; }
            // --inicio vem do "Iniciar com o Windows": abre a ilha mesmo numa cópia não instalada
            // (sem isso, uma cópia portátil marcada para iniciar com o Windows abria o instalador no boot)
            bool soRodar = args.Contains("--portatil") || args.Contains("--inicio");
            if (!Instalada && !soRodar) { Instalar(args.Contains("--silencioso"), args.Contains("--atualizada")); return; }

            bool nova;
            using (var mtx = new Mutex(true, Mutex_, out nova))
            {
                if (!nova)
                {
                    try { EventWaitHandle.OpenExisting(EvMostrar).Set(); } catch { }
                    return;
                }
                var sair = new EventWaitHandle(false, EventResetMode.AutoReset, EvSair);
                var mostrar = new EventWaitHandle(false, EventResetMode.AutoReset, EvMostrar);
                var ilha = new Ilha(args.Contains("--instalada"), args.Contains("--atualizada"));
                var t = new Thread(() =>
                {
                    while (true)
                    {
                        int i = WaitHandle.WaitAny(new WaitHandle[] { sair, mostrar });
                        try
                        {
                            if (i == 0) { ilha.BeginInvoke((Action)Application.Exit); return; }
                            ilha.BeginInvoke((Action)ilha.JaRodando);
                        }
                        catch { }
                    }
                }) { IsBackground = true };
                t.Start();
                Application.Run(ilha);
                mtx.ReleaseMutex();
            }
        }

        static void FecharAberta()
        {
            try { EventWaitHandle.OpenExisting(EvSair).Set(); } catch { return; }
            try
            {
                using (var m = new Mutex(false, Mutex_))
                {
                    try { if (m.WaitOne(4000)) m.ReleaseMutex(); }
                    catch (AbandonedMutexException) { }
                }
            }
            catch { }
            Thread.Sleep(150);
        }

        static void Instalar(bool silencioso, bool atualizada)
        {
            bool jaTem = File.Exists(ExeInstalado);
            bool iniciava = !jaTem || Config.IniciaComWindows;   // atualizar não religa quem desligou
            string msg = jaTem
                ? L.T("Atualizar a Ilha Dinâmica para esta versão?", "Update Ilha Dinâmica to this version?")
                : L.T("Instalar a Ilha Dinâmica?\n\nEla fica no topo da tela, mostra o que está tocando, o microfone e a câmera em uso e as notificações novas, some sozinha nos jogos em tela cheia e inicia junto com o Windows.\n\nPara abrir a ilha, encoste o mouse na borda de cima da tela, em cima dela. Com a ilha aberta, o botão direito abre as opções.", "Install Ilha Dinâmica?\n\nIt sits at the top of the screen and shows what's playing, the microphone and camera in use and new notifications. It hides by itself in fullscreen games and starts with Windows.\n\nTo open the island, rest the mouse on the top edge of the screen, over it. With the island open, right-click for options.");
            if (!silencioso && MessageBox.Show(msg, NomeBonito, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            try
            {
                FecharAberta();
                Directory.CreateDirectory(Pasta);
                for (int i = 0; ; i++)
                {
                    try { File.Copy(Application.ExecutablePath, ExeInstalado, true); break; }
                    catch (IOException) { if (i >= 10) throw; Thread.Sleep(300); }
                }

                Config.MarcarInicio(ExeInstalado, iniciava);
                if (!jaTem) Config.PadraoPrimeiraVez();
                Atalho.Criar(ExeInstalado, NomeBonito);   // para achar a ilha no Menu Iniciar depois de clicar em Sair

                using (var k = Registry.CurrentUser.CreateSubKey(ChaveDesinstalar))
                {
                    k.SetValue("DisplayName", NomeBonito);
                    k.SetValue("DisplayVersion", Versao);
                    k.SetValue("Publisher", "Júlio");
                    k.SetValue("DisplayIcon", ExeInstalado);
                    k.SetValue("InstallLocation", Pasta);
                    k.SetValue("UninstallString", "\"" + ExeInstalado + "\" --desinstalar");
                    k.SetValue("QuietUninstallString", "\"" + ExeInstalado + "\" --desinstalar --silencioso");
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    k.SetValue("EstimatedSize", (int)Math.Max(1, new FileInfo(ExeInstalado).Length / 1024), RegistryValueKind.DWord);
                }

                Process.Start(ExeInstalado, atualizada ? "--atualizada" : "--instalada");
            }
            catch (Exception e)
            {
                MessageBox.Show(L.T("Não deu para instalar:\n", "Couldn't install:\n") + e.Message, NomeBonito, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        static void Desinstalar(bool silencioso)
        {
            if (!silencioso &&
                MessageBox.Show(L.T("Desinstalar a Ilha Dinâmica?", "Uninstall Ilha Dinâmica?"), NomeBonito, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;
            FecharAberta();
            Config.MarcarInicio(ExeInstalado, false);
            Atalho.Remover(NomeBonito);
            try { Registry.CurrentUser.DeleteSubKeyTree(ChaveDesinstalar, false); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\IlhaDinamica", false); } catch { }
            // a pasta é apagada um instante depois que este processo fecha
            try
            {
                Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"" + Pasta + "\"")
                { CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, UseShellExecute = false });
            }
            catch { }
            if (!silencioso) MessageBox.Show(L.T("A Ilha Dinâmica foi removida.", "Ilha Dinâmica was removed."), NomeBonito, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    // Atalho no Menu Iniciar (pasta Programas do usuário), pelo próprio ShellLink do Windows
    static class Atalho
    {
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arquivo, int tam, IntPtr dados, int flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder nome, int tam);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string nome);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pasta, int tam);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pasta);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int tam);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short tecla);
            void SetHotkey(short tecla);
            void GetShowCmd(out int mostrar);
            void SetShowCmd(int mostrar);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder icone, int tam, out int indice);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string icone, int indice);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string relativo, int reservado);
            void Resolve(IntPtr janela, int flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string arquivo);
        }

        public static string Caminho(string nome)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), nome + ".lnk");
        }

        public static void Criar(string exe, string nome)
        {
            object o = null;
            try
            {
                o = new ShellLink();
                var l = (IShellLinkW)o;
                l.SetPath(exe);
                l.SetWorkingDirectory(Path.GetDirectoryName(exe));
                l.SetIconLocation(exe, 0);
                l.SetDescription(L.T("Abre a Ilha Dinâmica no topo da tela", "Opens Ilha Dinâmica at the top of the screen"));
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)o).Save(Caminho(nome), true);
            }
            catch { }
            finally { if (o != null) Marshal.ReleaseComObject(o); }
        }

        public static void Remover(string nome)
        {
            try { File.Delete(Caminho(nome)); } catch { }
        }
    }
}
