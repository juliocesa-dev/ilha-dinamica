using System;
using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace IlhaDinamica
{
    // Gravar a tela sem a ilha gravar nada: ela só chama o gravador do próprio Windows.
    //  - Windows 11: Ferramenta de Captura (Win+Shift+R): escolhe um pedaço da tela ou a tela toda.
    //    O link ms-screenclip://capture/video não serve: sem pacote MSIX ele só abre a janela da
    //    ferramenta (testado em 14/12/2026), por isso a ilha aperta o atalho.
    //  - Windows 10 (ou sem a ferramenta nova): Barra de Jogo (Win+Alt+R), grava a janela da frente;
    //    o mesmo atalho para a gravação.
    // O vídeo salvo aparece em Copiados (Copiados.EsperarGravacao).
    static class Gravador
    {
        public const int Nenhum = 0, Captura = 1, BarraDeJogo = 2;

        public static int Tipo()
        {
            if (Environment.OSVersion.Version.Build >= 22000 && CapturaGrava()) return Captura;
            if (Environment.OSVersion.Version.Major >= 10) return BarraDeJogo;
            return Nenhum;
        }

        // a gravação chegou na Ferramenta de Captura na versão 11.2211 (fim de 2022)
        static bool CapturaGrava()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"))
                {
                    if (k == null) return false;
                    foreach (var n in k.GetSubKeyNames())
                    {
                        if (!n.StartsWith("Microsoft.ScreenSketch_", StringComparison.OrdinalIgnoreCase)) continue;
                        var partes = n.Split('_');
                        Version v;
                        if (partes.Length > 1 && Version.TryParse(partes[1], out v) && (v.Major > 11 || (v.Major == 11 && v.Minor >= 2211))) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte sc, uint flags, UIntPtr extra);

        public static void Abrir(int tipo)
        {
            byte meio = tipo == Captura ? (byte)0x10 : (byte)0x12;   // Shift ou Alt
            keybd_event(0x5B, 0, 0, UIntPtr.Zero);
            keybd_event(meio, 0, 0, UIntPtr.Zero);
            keybd_event(0x52, 0, 0, UIntPtr.Zero);
            keybd_event(0x52, 0, 2, UIntPtr.Zero);
            keybd_event(meio, 0, 2, UIntPtr.Zero);
            keybd_event(0x5B, 0, 2, UIntPtr.Zero);
        }

        // ---------- miniatura do vídeo (a mesma do Explorer) ----------

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory { [PreserveSig] int GetImage(TAMANHO size, int flags, out IntPtr phbm); }
        [StructLayout(LayoutKind.Sequential)] struct TAMANHO { public int cx, cy; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

        public static Bitmap Miniatura(string arquivo, int px)
        {
            IShellItemImageFactory f = null;
            try
            {
                var iid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
                SHCreateItemFromParsingName(arquivo, IntPtr.Zero, ref iid, out f);
                IntPtr hb;
                if (f.GetImage(new TAMANHO { cx = 256, cy = 256 }, 0x8 | 0x1, out hb) != 0 || hb == IntPtr.Zero) return null;   // só miniatura, maior serve
                try { using (var img = Image.FromHbitmap(hb)) return Copiados.Miniatura(img, px); }
                finally { DeleteObject(hb); }
            }
            catch { return null; }
            finally { if (f != null) Marshal.ReleaseComObject(f); }
        }
    }
}
