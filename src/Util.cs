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
        public bool BolhaPrint = true;   // print novo: bolinha com a miniatura se solta da ilha por uns segundos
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
                        c.BolhaPrint = Convert.ToInt32(k.GetValue("BolhaPrint", 1)) != 0;
                        c.PularVolta = Pulo(k.GetValue("PularVolta"), 10);
                        c.PularFrente = Pulo(k.GetValue("PularFrente"), 30);
                        var gv = k.GetValue("Gravar");
                        c.Gravar = gv != null ? Convert.ToInt32(gv) != 0 : Gravador.Tipo() == Gravador.Captura;
                    }
            }
            catch { }
            return c;
        }

        // Padrões de quem instala pela primeira vez (a configuração que o autor usa). Só grava se ainda não
        // existe configuração nenhuma: atualização não passa por aqui e quem já usa a ilha não perde nada.
        // Os valores que faltam no registro continuam caindo nos padrões antigos de Carregar(), de propósito.
        public static void PadraoPrimeiraVez()
        {
            try
            {
                using (var existe = Registry.CurrentUser.OpenSubKey(Chave)) if (existe != null) return;
                var c = new Config
                {
                    Estilo = 1,                 // colada no topo
                    EsconderParada = false, ReservarTopo = false, Translucida = false,
                    SecCopiados = true, SecUso = true, SecBaterias = false, SecTimer = true, SecTerminal = true,
                    PlayerAberto = 1,           // metade, com calendário
                    BolhaPrint = true,
                    PularVolta = 10, PularFrente = 10,
                    Gravar = Gravador.Tipo() == Gravador.Captura
                };
                c.Salvar();
            }
            catch { }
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
                    k.SetValue("BolhaPrint", BolhaPrint ? 1 : 0, RegistryValueKind.DWord);
                    k.SetValue("PularVolta", PularVolta, RegistryValueKind.DWord);
                    k.SetValue("PularFrente", PularFrente, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        // Iniciar com o Windows = uma tarefa do Agendador "ao fazer logon", só deste usuário (não precisa
        // de admin). Antes era a chave Run, mas no Windows 11 26H2 o Explorer pulava a ilha no logon sem
        // dizer por quê, mesmo marcada como ativada em StartupApproved (o Steam e o Chrome, na mesma
        // chave, abriam). A entrada antiga do Run é apagada ao ligar ou desligar.
        const string Aprovados = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        const string Tarefa = "IlhaDinamica";

        static int Schtasks(string args)
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("schtasks.exe", args)
                { CreateNoWindow = true, UseShellExecute = false, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden };
                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return -1; }
                    return p.ExitCode;
                }
            }
            catch { return -1; }
        }

        static bool TemTarefa() { return Schtasks("/query /tn \"" + Tarefa + "\"") == 0; }

        // a chave Run das versões antigas (desativada no Gerenciador de Tarefas = ímpar em StartupApproved)
        static bool TemRunAntigo()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(Run))
                    if (k == null || k.GetValue(Program.Nome) == null) return false;
                using (var k = Registry.CurrentUser.OpenSubKey(Aprovados))
                {
                    var v = k == null ? null : k.GetValue(Program.Nome) as byte[];
                    return !(v != null && v.Length > 0 && (v[0] & 1) == 1);
                }
            }
            catch { return false; }
        }

        static void ApagarRunAntigo()
        {
            try { using (var k = Registry.CurrentUser.CreateSubKey(Run)) k.DeleteValue(Program.Nome, false); } catch { }
            try { using (var k = Registry.CurrentUser.CreateSubKey(Aprovados)) k.DeleteValue(Program.Nome, false); } catch { }
        }

        static bool? inicio;   // lido uma vez (o schtasks leva uns 50 ms) e atualizado quando a ilha muda

        public static void MarcarInicio(string exe, bool ligar)
        {
            inicio = ligar;
            ApagarRunAntigo();
            if (!ligar) { Schtasks("/delete /tn \"" + Tarefa + "\" /f"); return; }
            string usuario = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            Func<string, string> x = System.Security.SecurityElement.Escape;
            // Delay: deixa a barra de tarefas subir antes. Prioridade 4 = normal (a padrão das tarefas é
            // abaixo do normal). ExecutionTimeLimit PT0S: sem isso o Agendador fecha a ilha depois de 3 dias.
            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<RegistrationInfo><Description>" + x(Program.NomeBonito) + "</Description></RegistrationInfo>" +
                "<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + x(usuario) + "</UserId><Delay>PT3S</Delay></LogonTrigger></Triggers>" +
                "<Principals><Principal id=\"Author\"><UserId>" + x(usuario) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>" +
                "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority>" +
                "<IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings><Enabled>true</Enabled></Settings>" +
                "<Actions Context=\"Author\"><Exec><Command>" + x(exe) + "</Command><Arguments>--inicio</Arguments></Exec></Actions></Task>";
            string arq = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "IlhaDinamica-tarefa.xml");
            try
            {
                System.IO.File.WriteAllText(arq, xml, System.Text.Encoding.Unicode);
                Schtasks("/create /tn \"" + Tarefa + "\" /xml \"" + arq + "\" /f");
            }
            catch { }
            finally { try { System.IO.File.Delete(arq); } catch { } }
        }

        public static bool IniciaComWindows
        {
            get { if (inicio == null) inicio = TemTarefa() || TemRunAntigo(); return inicio.Value; }
            set { MarcarInicio(Application.ExecutablePath, value); }
        }
    }

    // Menu de botão direito escuro.
    // Como cada item do menu é desenhado
    sealed class Marca
    {
        public string Glifo;     // ícone (fonte de ícones do Windows)
        public int Tipo;         // 0 ação ou submenu, 1 chave liga/desliga, 2 escolha (✓), 3 título de grupo, 4 cabeçalho
        public string Direita;   // cabeçalho: texto cinza à direita (a versão)
    }

    // Menu do botão direito com a cara da ilha: preto, cantos arredondados (Windows 11), destaque em pílula,
    // ícone em cada item e chaves de ligar/desligar no lugar do ✓
    sealed class MenuIlha : ToolStripRenderer
    {
        public static readonly Color Fundo = Color.FromArgb(10, 10, 11), Hover = Color.FromArgb(38, 38, 42), Borda = Color.FromArgb(54, 54, 58),
            Branco = Color.FromArgb(245, 245, 247), Icone = Color.FromArgb(205, 205, 210), Cinza = Color.FromArgb(142, 142, 147),
            Apagado = Color.FromArgb(84, 84, 88), Trilho = Color.FromArgb(62, 62, 66);
        public static readonly bool Win11 = Environment.OSVersion.Version.Build >= 22000;
        public static readonly Font Normal = new Font("Segoe UI", 9.5f), Titulo = new Font("Segoe UI Semibold", 10.5f),
            Grupo = new Font("Segoe UI Semibold", 7.5f), Icones = FonteIcones(11f), IconesP = FonteIcones(8f);
        static bool arredondado;

        static Font FonteIcones(float pt)
        {
            var f = new Font("Segoe Fluent Icons", pt);
            if (f.Name == "Segoe Fluent Icons") return f;
            f.Dispose();
            return new Font("Segoe MDL2 Assets", pt);
        }

        // cantos arredondados e borda do próprio Windows 11 (no 10 fica a borda desenhada aqui)
        public static void Arredondar(ToolStripDropDown d)
        {
            if (!Win11) return;
            try
            {
                int v = 2, c = ColorTranslator.ToWin32(Borda);
                if (N.DwmSetWindowAttribute(d.Handle, 33, ref v, 4) == 0) arredondado = true;   // DWMWA_WINDOW_CORNER_PREFERENCE = arredondado
                N.DwmSetWindowAttribute(d.Handle, 34, ref c, 4);                                 // DWMWA_BORDER_COLOR
            }
            catch { }
        }

        static float K(Graphics g) { return g.DpiX / 96f; }
        static Marca M(ToolStripItem it) { return it.Tag as Marca ?? new Marca(); }
        const TextFormatFlags Centro = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        const TextFormatFlags Esq = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;

        // ícones com suavização em cinza (o ClearType deixa franjas coloridas no fundo preto)
        static readonly StringFormat sfIcone = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        static void Glifo(Graphics g, string t, Font f, RectangleF r, Color c)
        {
            var antes = g.TextRenderingHint;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using (var b = new SolidBrush(c)) g.DrawString(t, f, b, r, sfIcone);
            g.TextRenderingHint = antes;
        }

        static GraphicsPath Pilula(RectangleF r, float raio)
        {
            var p = new GraphicsPath(); float d = Math.Min(raio * 2, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { e.Graphics.Clear(Fundo); }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (arredondado) return;
            using (var p = new Pen(Borda)) e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }
        protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e) { }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            float k = K(e.Graphics); int y = e.Item.Height / 2;
            using (var p = new Pen(Borda)) e.Graphics.DrawLine(p, 12 * k, y, e.Item.Width - 12 * k, y);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            var r = e.ArrowRectangle; r.X -= (int)(4 * K(e.Graphics));
            Glifo(e.Graphics, "\uE76C", IconesP, r, e.Item.Enabled ? Cinza : Apagado);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var it = e.Item; var m = M(it); var g = e.Graphics; float k = K(g);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var mi = it as ToolStripMenuItem;
            bool marcado = mi != null && mi.Checked;
            if (m.Tipo < 3 && it.Enabled && (it.Selected || (mi != null && mi.DropDown.Visible)))
                using (var b = new SolidBrush(Hover))
                using (var p = Pilula(new RectangleF(5 * k, 1 * k, it.Width - 10 * k, it.Height - 2 * k), 7 * k)) g.FillPath(b, p);
            if (m.Tipo == 1)
            {
                // chave: trilho branco com bolinha preta quando ligada, cinza quando desligada
                float w = 30 * k, h = 17 * k, x = it.Width - 14 * k - w, y = (it.Height - h) / 2f;
                Color ct = !it.Enabled ? Color.FromArgb(34, 34, 38) : marcado ? Branco : Trilho;
                using (var b = new SolidBrush(ct)) using (var p = Pilula(new RectangleF(x, y, w, h), h / 2)) g.FillPath(b, p);
                float d = h - 4 * k, bx = marcado ? x + w - 2 * k - d : x + 2 * k;
                Color cb = !it.Enabled ? Apagado : marcado ? Color.Black : Color.FromArgb(205, 205, 210);
                using (var b = new SolidBrush(cb)) g.FillEllipse(b, bx, y + 2 * k, d, d);
            }
            else if (m.Tipo == 2 && marcado)
                Glifo(g, "\uE73E", Icones, new RectangleF(it.Width - 38 * k, 0, 24 * k, it.Height), Branco);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var it = e.Item; var m = M(it); var g = e.Graphics; float k = K(g);
            if (e.Text != it.Text) return;   // coluna do atalho: só guarda o espaço da chave à direita
            if (m.Tipo == 4)
            {
                var r = new Rectangle((int)(14 * k), 0, it.Width - (int)(28 * k), it.Height);
                TextRenderer.DrawText(g, it.Text, Titulo, r, Branco, Esq);
                if (m.Direita != null) TextRenderer.DrawText(g, m.Direita, Normal, r, Cinza, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                return;
            }
            if (m.Tipo == 3)
            {
                TextRenderer.DrawText(g, it.Text, Grupo, new Rectangle((int)(14 * k), 0, it.Width, it.Height), Cinza, Esq);
                return;
            }
            if (m.Glifo != null)
                Glifo(g, m.Glifo, Icones, new RectangleF(9 * k, 0, 26 * k, it.Height), it.Enabled ? Icone : Apagado);
            var tr = e.TextRectangle; tr.X = (int)(40 * k); tr.Width = it.Width - tr.X - (int)(14 * k);
            TextRenderer.DrawText(g, it.Text, Normal, tr, it.Enabled ? Branco : Apagado, Esq);
        }
    }
}
