using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Windows.Foundation;

namespace IlhaDinamica
{
    // Transforma uma operação do WinRT em Task (o .NET Framework não tem GetAwaiter para os .winmd separados).
    static class W
    {
        public static Task<T> Op<T>(IAsyncOperation<T> op)
        {
            var tcs = new TaskCompletionSource<T>();
            op.Completed = (o, s) =>
            {
                try
                {
                    if (s == AsyncStatus.Completed) tcs.TrySetResult(o.GetResults());
                    else tcs.TrySetException(o.ErrorCode ?? new Exception("operação cancelada"));
                }
                catch (Exception e) { tcs.TrySetException(e); }
            };
            return tcs.Task;
        }
    }

    // Mola (física simples): dá o movimento "elástico" das animações.
    sealed class Mola
    {
        public double X, V, Alvo, K, Z, Eps = 0.02;
        public Mola(double x, double k, double z) { X = x; Alvo = x; K = k; Z = z; }
        // Passo pela solução exata da mola (não por aproximação quadro a quadro): o movimento sai igual
        // com qualquer intervalo entre quadros, sem tremer quando o monitor varia a taxa (VRR).
        public bool Passo(double dt)
        {
            if (X == Alvo && V == 0) return false;
            double w = Math.Sqrt(K), x0 = X - Alvo, v0 = V, x, v;
            if (Z < 0.999)
            {
                double wd = w * Math.Sqrt(1 - Z * Z), e = Math.Exp(-Z * w * dt), co = Math.Cos(wd * dt), si = Math.Sin(wd * dt);
                x = e * (x0 * co + (v0 + Z * w * x0) / wd * si);
                v = e * (v0 * co - (Z * w * v0 + w * w * x0) / wd * si);
            }
            else if (Z < 1.001)
            {
                double e = Math.Exp(-w * dt), b = v0 + w * x0;
                x = (x0 + b * dt) * e;
                v = (v0 - w * b * dt) * e;
            }
            else
            {
                double q = Math.Sqrt(Z * Z - 1), r1 = -w * (Z - q), r2 = -w * (Z + q);
                double c2 = (v0 - r1 * x0) / (r2 - r1), c1 = x0 - c2, e1 = Math.Exp(r1 * dt), e2 = Math.Exp(r2 * dt);
                x = c1 * e1 + c2 * e2;
                v = r1 * c1 * e1 + r2 * c2 * e2;
            }
            X = Alvo + x; V = v;
            if (Math.Abs(Alvo - X) < Eps && Math.Abs(V) < Eps * 3) { X = Alvo; V = 0; return false; }
            return true;
        }
    }

    sealed class Aviso
    {
        public bool UsaCapa;
        public string Glifo;          // caractere da fonte de ícones do Windows
        public Color CorGlifo = Color.White;
        public string T1 = "", T2 = "";
        public bool DuasLinhas;
        public double Ate;
    }

    // Nomes bonitos para os apps (vem do registro ou do player).
    static class Nomes
    {
        static readonly Dictionary<string, string> mapa = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            {"chrome","Chrome"},{"msedge","Edge"},{"firefox","Firefox"},{"spotify","Spotify"},{"opera","Opera"},
            {"brave","Brave"},{"vivaldi","Vivaldi"},{"vlc","VLC"},{"discord","Discord"},{"obs64","OBS"},{"obs","OBS"},
            {"whatsappdesktop","WhatsApp"},{"whatsapp","WhatsApp"},{"ms-teams","Teams"},{"teams","Teams"},{"zoom","Zoom"},
            {"slack","Slack"},{"telegram","Telegram"},{"zunemusic","Media Player"},{"windowscamera",L.T("Câmera", "Camera")},
            {"windowssoundrecorder",L.T("Gravador", "Sound Recorder")},{"steamwebhelper","Steam"},{"steam","Steam"},{"deezer","Deezer"},
            {"applemusic","Apple Music"},{"tidal","TIDAL"},{"claude","Claude"}
        };

        public static string DeAumid(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            string a = id;
            int i = a.LastIndexOf('!');
            if (i >= 0) a = a.Substring(i + 1);
            int b = Math.Max(a.LastIndexOf('\\'), a.LastIndexOf('/'));
            if (b >= 0) a = a.Substring(b + 1);
            return Limpa(a);
        }

        public static string DeChave(string n, bool naoEmpacotado)
        {
            string a = n;
            if (naoEmpacotado) { int i = a.LastIndexOf('#'); if (i >= 0) a = a.Substring(i + 1); }
            else { int u = a.IndexOf('_'); if (u > 0) a = a.Substring(0, u); }
            return Limpa(a);
        }

        static string Limpa(string a)
        {
            if (a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) a = a.Substring(0, a.Length - 4);
            int d = a.LastIndexOf('.');
            if (d >= 0 && d < a.Length - 1 && a[d + 1] != '_') a = a.Substring(d + 1);
            else if (d > 0) a = a.Substring(0, d);
            string m;
            if (mapa.TryGetValue(a, out m)) return m;
            foreach (var kv in mapa) if (kv.Key.Length >= 5 && a.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0) return kv.Value;
            return a.Length > 0 ? char.ToUpper(a[0]) + a.Substring(1) : a;
        }
    }

    // Preferências guardadas em HKCU\Software\IlhaDinamica.
    // Idioma da interface: português quando o Windows está em português, inglês em qualquer outro.
    // Decide uma vez, ao abrir; os dois textos de cada frase já estão no exe, nada é carregado.
    // ILHA_IDIOMA=en (ou pt) força um idioma, para testar.
    static class L
    {
        public static readonly bool Pt = Decidir();

        static bool Decidir()
        {
            var f = Environment.GetEnvironmentVariable("ILHA_IDIOMA");
            if (!string.IsNullOrEmpty(f)) return f.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
            return System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt";
        }

        public static string T(string pt, string en) { return Pt ? pt : en; }
    }

    sealed class Config
    {
        public int Estilo;            // 0 = ilha flutuante, 1 = colada no topo
        public bool EsconderParada;   // some quando não tem nada acontecendo
        public bool ReservarTopo;     // reserva uma faixa no topo (as janelas maximizadas começam abaixo da ilha)
        // seções da ilha aberta (cada uma desligada não gasta nada)
        public bool SecCopiados = true, SecUso = true, SecBaterias, SecTimer = true, SecTerminal = true;
        public bool Gravar;
        public bool Translucida = true;   // parada há uns segundos, a ilha fica meio transparente (aparece de novo com novidade)
        public int PlayerAberto;   // player aberto: 0 inteiro, 1 metade com calendário, 2 capa de fundo
        public int PularVolta = 10, PularFrente = 30;   // segundos dos botões de voltar e avançar do player
        public static readonly int[] OpcoesPulo = { 5, 10, 15, 30, 60 };
        static int Pulo(object v, int padrao) { int n = Convert.ToInt32(v ?? padrao); return n >= 1 && n <= 600 ? n : padrao; }

        const string Chave = @"Software\IlhaDinamica";
        const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static Config Carregar()
        {
            var c = new Config { Gravar = Gravador.Tipo() == Gravador.Captura };
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(Chave))
                    if (k != null)
                    {
                        c.Estilo = Convert.ToInt32(k.GetValue("Estilo", 0));
                        c.EsconderParada = Convert.ToInt32(k.GetValue("EsconderParada", 0)) != 0;
                        c.ReservarTopo = Convert.ToInt32(k.GetValue("ReservarTopo", 0)) != 0;
                        c.SecCopiados = Convert.ToInt32(k.GetValue("SecCopiados", 1)) != 0;
                        c.SecUso = Convert.ToInt32(k.GetValue("SecUso", 1)) != 0;
                        c.SecBaterias = Convert.ToInt32(k.GetValue("SecBaterias", 0)) != 0;
                        c.SecTimer = Convert.ToInt32(k.GetValue("SecTimer", 1)) != 0;
                        c.SecTerminal = Convert.ToInt32(k.GetValue("SecTerminal", 1)) != 0;
                        c.Translucida = Convert.ToInt32(k.GetValue("Translucida", 1)) != 0;
                        // PlayerDividido era o nome antigo (1.6): ligado = metade
                        c.PlayerAberto = Math.Max(0, Math.Min(2, Convert.ToInt32(k.GetValue("PlayerAberto", Convert.ToInt32(k.GetValue("PlayerDividido", 0)) != 0 ? 1 : 0))));
                        c.PularVolta = Pulo(k.GetValue("PularVolta"), 10);
                        c.PularFrente = Pulo(k.GetValue("PularFrente"), 30);
                        var gv = k.GetValue("Gravar");
                        c.Gravar = gv != null ? Convert.ToInt32(gv) != 0 : Gravador.Tipo() == Gravador.Captura;
                    }
            }
            catch { }
            return c;
        }

        public void Salvar()
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Chave))
                {
                    k.SetValue("Estilo", Estilo, RegistryValueKind.DWord);
                    k.SetValue("EsconderParada", EsconderParada ? 1 : 0, RegistryValueKind.DWord);
                    k.SetValue("ReservarTopo", ReservarTopo ? 1 : 0, RegistryValueKind.DWord);
                    k.SetValue("SecCopiados", SecCopiados ? 1 : 0, RegistryValueKind.DWord);
                    k.SetValue("SecUso", SecUso ? 1 : 0, RegistryValueKind.DWord);
                    k.SetValue("SecBaterias", SecBaterias ? 1 : 0, RegistryValueKind.DWord);
                    k.SetValue("SecTimer", SecTimer ? 1 : 0, RegistryValueKind.DWord);
                    k.SetValue("SecTerminal", SecTerminal ? 1 : 0, RegistryValueKind.DWord);
                    k.SetValue("Gravar", Gravar ? 1 : 0, RegistryValueKind.DWord);
                    k.SetValue("Translucida", Translucida ? 1 : 0, RegistryValueKind.DWord);
                    k.SetValue("PlayerAberto", PlayerAberto, RegistryValueKind.DWord);
                    k.SetValue("PularVolta", PularVolta, RegistryValueKind.DWord);
                    k.SetValue("PularFrente", PularFrente, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        // "Aplicativos de inicialização" (Gerenciador de Tarefas / Configurações). O primeiro byte
        // diz o estado: par = ativado, ímpar = desativado. No Windows 11 26H2 uma entrada do Run sem
        // marca aqui não é aberta no boot, por isso a ilha se marca como ativada ao ligar a opção.
        const string Aprovados = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        static bool DesativadoNoGerenciador()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(Aprovados))
                {
                    var v = k == null ? null : k.GetValue(Program.Nome) as byte[];
                    return v != null && v.Length > 0 && (v[0] & 1) == 1;
                }
            }
            catch { return false; }
        }

        public static void MarcarInicio(string exe, bool ligar)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Run))
                {
                    if (ligar) k.SetValue(Program.Nome, "\"" + exe + "\" --inicio");
                    else k.DeleteValue(Program.Nome, false);
                }
                using (var k = Registry.CurrentUser.CreateSubKey(Aprovados))
                {
                    if (ligar) k.SetValue(Program.Nome, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
                    else k.DeleteValue(Program.Nome, false);
                }
            }
            catch { }
        }

        public static bool IniciaComWindows
        {
            get
            {
                try { using (var k = Registry.CurrentUser.OpenSubKey(Run)) if (k == null || k.GetValue(Program.Nome) == null) return false; }
                catch { return false; }
                return !DesativadoNoGerenciador();
            }
            set { MarcarInicio(Application.ExecutablePath, value); }
        }
    }

    // Menu de botão direito escuro.
    sealed class MenuEscuro : ToolStripProfessionalRenderer
    {
        public MenuEscuro() : base(new Cores()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Color.FromArgb(242, 242, 247) : Color.FromArgb(110, 110, 115);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = e.ImageRectangle;
            using (var p = new Pen(Color.White, 1.8f))
                g.DrawLines(p, new[] {
                    new PointF(r.Left + r.Width * 0.2f, r.Top + r.Height * 0.52f),
                    new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.74f),
                    new PointF(r.Left + r.Width * 0.82f, r.Top + r.Height * 0.28f) });
        }

        sealed class Cores : ProfessionalColorTable
        {
            static readonly Color fundo = Color.FromArgb(28, 28, 30), sel = Color.FromArgb(48, 48, 52), borda = Color.FromArgb(58, 58, 60);
            public override Color ToolStripDropDownBackground { get { return fundo; } }
            public override Color ImageMarginGradientBegin { get { return fundo; } }
            public override Color ImageMarginGradientMiddle { get { return fundo; } }
            public override Color ImageMarginGradientEnd { get { return fundo; } }
            public override Color MenuBorder { get { return borda; } }
            public override Color MenuItemBorder { get { return sel; } }
            public override Color MenuItemSelected { get { return sel; } }
            public override Color MenuItemSelectedGradientBegin { get { return sel; } }
            public override Color MenuItemSelectedGradientEnd { get { return sel; } }
            public override Color SeparatorDark { get { return borda; } }
            public override Color SeparatorLight { get { return fundo; } }
            public override Color CheckBackground { get { return fundo; } }
            public override Color CheckSelectedBackground { get { return sel; } }
            public override Color CheckPressedBackground { get { return sel; } }
        }
    }
}
