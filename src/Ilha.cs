using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace IlhaDinamica
{
    enum Modo { Parada, Midia, Aviso, Aberta, Crono }

    // A ilha: uma janela "em camadas" (layered) sem borda, sempre no topo, que nunca rouba o foco.
    //
    // Abas do navegador: enquanto fechada, a ilha deixa o clique passar e, com o mouse em cima,
    // fica quase transparente (dá para ver e clicar a aba embaixo). Para abrir, encoste o mouse
    // na borda de cima da tela, em cima da ilha. Opcional: "Reservar espaço no topo" (Faixa.cs).
    //
    // Fluidez: os quadros são feitos na frequência do monitor (um timer de alta resolução numa
    // thread que só avisa a janela), e só enquanto alguma coisa se mexe. Parada, a ilha não gasta nada.
    sealed class Ilha : Form
    {
        readonly Config cfg = Config.Carregar();
        readonly Midia midia = new Midia();
        readonly Privacidade priv = new Privacidade();
        readonly Eventos eventos = new Eventos();
        readonly bool recemInstalada, atualizada;
        Faixa faixa;
        readonly Copiados copiados = new Copiados();
        readonly Sistema sis = new Sistema();

        // seções da ilha aberta, trocadas com a rodinha do mouse:
        // agora (mídia ou relógio), copiados e prints, sistema e baterias, timer. Cada uma (menos
        // a primeira) pode ser desligada no menu L.T("Seções", "Sections"); desligada, não gasta nada.
        const int PAgora = 0, PCop = 1, PSis = 2, PTimer = 3, PTerm = 4;

        // seção Terminal (Terminal.cs): a ilha só pega o teclado depois de um clique nessa seção
        readonly Terminal term = new Terminal();
        string termEntrada = "";
        int termCursor, termHist = -1, termRolagem, termAvisoPendente;
        bool termFocado;
        IntPtr termAntes;   // janela que estava na frente, para devolver o foco ao sair
        Font fMono; float monoW;
        // seleção na saída (índices absolutos de Terminal.Linhas) e onde as linhas foram desenhadas
        // a seleção é de caractere: começa em (selA, selAC) e vai até (selB, selBC), linha e coluna
        int selA = -1, selB = -1, selAC, selBC; bool arrastandoSel, selMoveu;
        double ultimoDuplo = -10; Point ondeDuplo;
        int entAncora = -1, termEntDe; bool arrastandoEnt, caretOn = true; double entDuploEm = -10;
        RectangleF termCaixaR; float termEntX; System.Windows.Forms.Timer tPisca;
        RectangleF termSaidaR; float termTopoY, termLh, termX0; int termPrimeira, termVisiveis;
        List<Terminal.Linha> termVis = new List<Terminal.Linha>();   // linhas desenhadas por último
        double termCopiadoAte;
        readonly StringFormat sfMono = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces, LineAlignment = StringAlignment.Center };
        int pagina, dirPag;
        readonly Crono crono = new Crono();
        readonly System.Windows.Forms.Timer tCrono = new System.Windows.Forms.Timer { Interval = 250 };
        RectangleF barraHit, barraR; bool sobreBarra, arrastandoBarra; float barraFr;
        double rodaAcum, rodaUltima, rodaTravaAte;
        readonly Dictionary<int, ItemCopiado> btnItem = new Dictionary<int, ItemCopiado>();
        int apertado = -1; Point apertadoEm; bool arrastando;

        // animação: largura, altura, deslocamento vertical, transparência
        readonly Mola mW = new Mola(124, 420, 0.72);
        readonly Mola mH = new Mola(32, 420, 0.8);
        readonly Mola mY = new Mola(-50, 300, 0.82);
        readonly Mola mA = new Mola(0, 600, 1.0) { Eps = 0.003 };
        readonly Mola mPag = new Mola(0, 380, 0.78) { Eps = 0.002 };   // posição do marcador de seção (em seções)
        readonly Mola mB = new Mola(0, 240, 0.6) { Eps = 0.002 };   // bolinha do print: 0 dentro da ilha, 1 solta
        ItemCopiado bolha; double bolhaAte; RectangleF bolhaR; bool bolhaApertada, bolhaClicavel, bolhaArrastando; Point bolhaApertoEm;

        float s = 1f;
        N.RECT mon; IntPtr monH;
        int cw, ch, winX, winY;
        IntPtr telaDC, telaBmp, telaOld, telaBits;
        Bitmap tela; Graphics g;
        Font fTit, fSub, fMini, fRel, fIco, fIcoG, fPulo;
        readonly StringFormat sfE = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center };
        readonly StringFormat sfD = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        readonly StringFormat sfC = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        readonly StringFormat sfM = new StringFormat(StringFormatFlags.LineLimit) { Trimming = StringTrimming.EllipsisWord, LineAlignment = StringAlignment.Near };   // só linhas inteiras, a última com "…"
        Font fAnel, fCard, fIcoM, fIcoP;

        Modo modo = Modo.Parada; double modoDesde;
        double fadeAtraso = 0.03, fadeDur = 0.13;   // entrada do conteúdo (a troca de seção usa uma mais rápida)
        double trocaEm = -100, perdeuMidiaEm = -100; bool tinhaMidia;
        string tituloAnterior = "", ultimoTitulo = "";
        // translúcida: sem novidade por uns segundos, a ilha fechada fica com metade da opacidade
        const double DescansoApos = 4, OpacidadeDescanso = 0.5;
        double atividadeEm; bool descansando;
        bool Descansando(double t) { return cfg.Translucida && !aberta && t - atividadeEm > DescansoApos; }
        void Atividade() { atividadeEm = Agora; }   // troca de música: só um detalhe, sem mudar o tamanho
        bool aberta, escondidaJogo, fantasma, menuAberto, janelaVisivel = true;
        double naBorda = -1, saindo = -1, abertaDesde, bumpAte, proxTela, pausadoDesde = -100;
        bool tocavaAntes, primeiraMidia = true;
        int notif;
        Aviso aviso;
        RectangleF ultimoDesenho;

        readonly List<RectangleF> btnR = new List<RectangleF>();
        readonly List<Action> btnA = new List<Action>();
        int hover = -1;

        // ritmo dos quadros: 0 = parado, 1 = no ritmo do monitor, 2 = devagar (só o equalizador, ~30 qps)
        const int WM_QUADRO = 0x8001;
        volatile int ritmo; int pendente;
        readonly AutoResetEvent acordar = new AutoResetEvent(false);
        IntPtr hwnd;

        readonly System.Windows.Forms.Timer tPoll = new System.Windows.Forms.Timer { Interval = 80 };
        readonly System.Windows.Forms.Timer tSeg = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly Stopwatch rel = Stopwatch.StartNew();
        double ultimo;

        Bitmap capaFonte; readonly Dictionary<int, Bitmap> capaCache = new Dictionary<int, Bitmap>();
        Bitmap capaFundo;   // capa recortada e escurecida no tamanho da ilha aberta (só no jeito "capa de fundo")

        static readonly Color Laranja = Color.FromArgb(255, 159, 10), Verde = Color.FromArgb(48, 209, 88),
            Cinza = Color.FromArgb(160, 160, 166), CinzaEsc = Color.FromArgb(112, 112, 118), Vermelho = Color.FromArgb(255, 69, 58);

        const string GVideo = "\uE714";
        readonly int tipoGravador = Gravador.Tipo();
        bool gravandoBarra, foraDaCaptura;
        const string GTimer = "\uE916", GFechar = "\uE711", GZerar = "\uE72C";
        const string GMic = "", GCam = "", GOk = "", GInfo = "", GMusica = "";

        double Agora { get { return rel.Elapsed.TotalSeconds; } }
        static readonly uint meuPid = (uint)Process.GetCurrentProcess().Id;
        float TopoIlha { get { return cfg.Estilo == 0 ? 6 * s : 0; } }

        public Ilha(bool recemInstalada, bool atualizada)
        {
            this.recemInstalada = recemInstalada; this.atualizada = atualizada;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Text = Program.NomeBonito;
            tPoll.Tick += (a, b) => Vigiar();
            tSeg.Tick += (a, b) => { if (aberta && pagina == PSis) sis.Amostrar(Agora, cfg.SecUso); Pedir(); };
            tCrono.Tick += (a, b) => TickCrono();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= N.WS_EX_LAYERED | N.WS_EX_TOOLWINDOW | N.WS_EX_NOACTIVATE | N.WS_EX_TOPMOST | N.WS_EX_TRANSPARENT;
                return cp;
            }
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override void OnPaint(PaintEventArgs e) { }
        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Copiados.WM_CLIPBOARDUPDATE) { copiados.Avisado(); return; }
            if (m.Msg == WM_SHELLHOOK && arrastando && (m.WParam.ToInt64() & 0xFFFF) == 0x8006) { TrazerDaBarra(m.LParam); return; }   // HSHELL_FLASH
            if (m.Msg == WM_QUADRO) { Interlocked.Exchange(ref pendente, 0); Quadro(); return; }
            if (m.Msg == 0x0021) { m.Result = (IntPtr)(aberta && pagina == PTerm ? 1 : 3); return; }   // WM_MOUSEACTIVATE: só ativa no terminal
            base.WndProc(ref m);
        }

        // Modo de teste: desenha cada estado num PNG (IlhaDinamica.exe --retratos pasta).
        public void Retratos(string pasta)
        {
            System.IO.Directory.CreateDirectory(pasta);
            hwnd = Handle;
            Reposicionar();
            var capa = new Bitmap(160, 160);
            using (var gg = Graphics.FromImage(capa))
            using (var lb = new LinearGradientBrush(new Rectangle(0, 0, 160, 160), Color.FromArgb(255, 70, 120), Color.FromArgb(90, 40, 200), 45f))
                gg.FillRectangle(lb, 0, 0, 160, 160);
            midia.Simular("Blinding Lights", "The Weeknd", "Spotify", capa, Color.FromArgb(255, 110, 160), true, 200, 71);
            double conteudo = 1; bool trocandoPag = false;
            Action<string> foto = nome =>
            {
                AtualizarAlvo();
                foreach (var m in new[] { mW, mH, mY, mA }) { m.X = m.Alvo; m.V = 0; }
                if (!trocandoPag) { mPag.X = mPag.Alvo = Math.Max(0, Paginas().IndexOf(pagina)); mPag.V = 0; }
                modoDesde = Agora - 0.03 - 0.13 * (1 - conteudo) - (conteudo >= 1 ? 1 : 0);
                ultimoDesenho = new RectangleF(0, 0, cw, ch);
                Desenhar();
                tela.Save(System.IO.Path.Combine(pasta, nome + ".png"), ImageFormat.Png);
            };
            mY.Alvo = 0; mA.Alvo = 1;
            midia.Tem = false; foto("1_parada");
            notif = 1; priv.Mic = new List<string> { "Discord" }; foto("2_parada_pontos");
            notif = 0; priv.Mic = new List<string>(); midia.Tem = true; foto("3_tocando");
            aviso = new Aviso { UsaCapa = true, T1 = midia.Titulo, T2 = midia.Artista, DuasLinhas = true, Ate = Agora + 9 }; foto("4_aviso_musica");
            MostrarAviso(GMic, Laranja, L.T("Microfone ligado", "Microphone on"), "Discord"); foto("5_aviso_mic");
            aviso = null; aberta = true; foto("6_aberta_midia");
            conteudo = 0.5; foto("6b_aberta_meio_fade"); conteudo = 1;
            midia.Tem = false; notif = 2; priv.Mic = new List<string> { "Discord" }; foto("7_aberta_relogio");
            cfg.Estilo = 1; aberta = false; midia.Tem = true; foto("8_colada_tocando");
            aberta = true; foto("9_colada_aberta");
            cfg.SecCopiados = cfg.SecUso = cfg.SecBaterias = cfg.SecTimer = true;
            cfg.Estilo = 0; aberta = true; midia.Tem = true; pagina = PCop; foto("10_secao_copiados_vazia");
            var print = new Bitmap(320, 200);
            using (var gp = Graphics.FromImage(print)) { gp.Clear(Color.FromArgb(32, 33, 36)); gp.FillRectangle(Brushes.SteelBlue, 20, 20, 140, 90); gp.FillRectangle(Brushes.Gainsboro, 180, 30, 110, 12); gp.FillRectangle(Brushes.Gray, 180, 52, 90, 10); }
            copiados.Itens.Add(new ItemCopiado { Texto = "git commit -m \"feature: ilha dinâmica com seções\"" });
            copiados.Itens.Add(new ItemCopiado { Imagem = true, Base = Copiados.Miniatura(print, 160) });
            copiados.Itens.Add(new ItemCopiado { Texto = "Reunião amanhã às 15h, sala 3. Levar o relatório impresso e o pendrive." });
            copiados.Itens.Add(new ItemCopiado { Imagem = true, Base = Copiados.Miniatura(capa, 160) });
            copiados.Itens.Add(new ItemCopiado { Texto = "https://github.com/" });
            copiados.Itens.Add(new ItemCopiado { Texto = "sexto item" });
            cfg.Gravar = true;
            copiados.Itens.Insert(0, new ItemCopiado { Video = true, Base = Copiados.Miniatura(print, 160) });
            foto("11_secao_copiados");
            cfg.Estilo = 1; foto("11b_copiados_colada"); cfg.Estilo = 0;
            pagina = PSis; sis.Cpu = 12; sis.Ram = 48; sis.Gpu = 31; sis.GpuTemp = 52; sis.BateriasLidas = true; foto("12_secao_sistema_sem_bateria");
            sis.Baterias = new List<Bateria> { new Bateria { Nome = "WH-1000XM5", Pct = 80, Glifo = "\uE7F6" }, new Bateria { Nome = "Controle Xbox", Pct = 15, Glifo = "\uE7FC" } };
            foto("13_secao_sistema");
            trocandoPag = true; mPag.Alvo = 2; mPag.X = 1.55; mPag.V = 5; foto("13c_trocando_secao"); trocandoPag = false;
            cfg.SecUso = false; foto("13b_so_baterias"); cfg.SecUso = true;
            pagina = PTimer; foto("14_timer_vazio");
            crono.Somar(TimeSpan.FromMinutes(5)); crono.TimerPlayPausa(); foto("15_timer_andando");
            cfg.Estilo = 1; foto("15b_timer_colada"); cfg.Estilo = 0;
            crono.ModoTimer = false; crono.CronoPlayPausa(); foto("16_cronometro");
            cfg.Estilo = 1; foto("16b_cronometro_colada"); cfg.Estilo = 0;
            pagina = PAgora; aberta = false; foto("17_compacta_timer");
            crono.TimerZerar(); crono.CronoZerar(); crono.ModoTimer = true;
            notif = 1; foto("18_compacta_tocando_ponto"); notif = 0;
            midia.Simular("Um título bem comprido que não cabe inteiro na ilha", "Artista", "Chrome", capa, Color.FromArgb(255, 110, 160), true, 200, 71);
            foto("19_compacta_titulo_longo");
            tituloAnterior = "Blinding Lights";
            foreach (var q in new[] { 0.08, 0.2, 0.32 }) { trocaEm = Agora - q; foto("19_troca_" + (int)(q * 100)); }
            midia.Simular(Midia.LinhaTeste("primeira linha do tweet\n\nsegunda linha 🔊\r\nterceira"), "Usuário", "Chrome", capa, Color.FromArgb(255, 110, 160), true, 30, 5);
            trocaEm = -100; foto("19b_titulo_com_quebras"); aberta = true; foto("19c_aberta_titulo_com_quebras"); aberta = false;
            trocaEm = -100;
            aberta = true; sobreBarra = true; foto("20_aberta_barra_grossa"); sobreBarra = false;
            int playerAntes = cfg.PlayerAberto;
            cfg.PlayerAberto = 1; foto("20b_player_dividido"); cfg.PlayerAberto = 2; foto("20d_capa_fundo_quebras"); cfg.PlayerAberto = playerAntes;
            midia.Simular("Blinding Lights", "The Weeknd", "Spotify", capa, Color.FromArgb(255, 110, 160), true, 200, 71);
            cfg.PlayerAberto = 1; foto("20c_player_dividido");
            cfg.Estilo = 1; foto("20c_player_dividido_colada"); cfg.Estilo = 0;
            cfg.PlayerAberto = 2; foto("20e_capa_fundo"); conteudo = 0.5; foto("20f_capa_fundo_abrindo"); conteudo = 1;
            cfg.PlayerAberto = 0; foto("20g_player_inteiro"); cfg.PlayerAberto = playerAntes;
            // dois apps com mídia: pílula de troca no lugar do nome do app
            midia.Quantas = 2;
            cfg.PlayerAberto = 0; foto("20h_troca_app_inteiro"); cfg.PlayerAberto = 1; foto("20h_troca_app_dividido");
            cfg.PlayerAberto = 2; foto("20h_troca_app_fundo"); cfg.Estilo = 1; cfg.PlayerAberto = 1; foto("20h_troca_app_dividido_colada"); cfg.Estilo = 0;
            cfg.PlayerAberto = playerAntes; midia.Quantas = 0;
            pagina = PTerm; aberta = true; foto("21_terminal_vazio");
            term.Simular(@"C:\Users\User\IlhaDinamica", "> git status", "On branch main", "Your branch is up to date with 'origin/main'.", "",
                "nothing to commit, working tree clean", "> Get-Item nada",
                "! Get-Item : Não é possível localizar o caminho 'C:\\Users\\User\\IlhaDinamica\\nada' porque ele não existe.");
            termEntrada = "ping 1.1.1.1 -n 2"; termCursor = termEntrada.Length; termFocado = true; foto("22_terminal"); int est22 = cfg.Estilo; cfg.Estilo = 1; foto("22b_terminal_colada"); cfg.Estilo = 0; foto("22c_terminal_flutuante"); cfg.Estilo = est22;
            selA = 4; selAC = 8; selB = 6; selBC = 20; foto("23_terminal_selecao");
            selA = selB = 5; selAC = 0; selBC = 8; foto("24_terminal_palavra"); LimparSelecao();
            termEntrada = "git commit -m \"terminal na ilha\""; termCursor = 10; entAncora = 4; foto("25_caixa_selecao"); entAncora = -1;
            termFocado = false; termEntrada = ""; termCursor = 0; term.Limpar();
            pagina = 0;
            // bolinha do print: solta, se soltando (pescoço) e na ilha colada
            int estiloAntes = cfg.Estilo;
            cfg.Estilo = 0; aberta = false; aviso = null; midia.Tem = true; notif = 0; priv.Mic = new List<string>();
            bolha = new ItemCopiado { Imagem = true, Base = Copiados.Miniatura(capa, 160) };
            foreach (var q in new[] { 0.1, 0.25, 0.4, 0.55, 0.75, 1.0 }) { mB.X = q; foto("27_bolha_" + (int)(q * 100)); }
            cfg.Estilo = 1; foreach (var q in new[] { 0.1, 0.25, 0.4, 0.55, 0.75, 1.0 }) { mB.X = q; foto("27_bolha_colada_" + (int)(q * 100)); }
            midia.Tem = false; cfg.Estilo = 0; mB.X = 1; foto("27_bolha_parada");
            cfg.Estilo = estiloAntes; midia.Tem = true; mB.X = 0; LimparBolha();
            RetratoMenu(pasta);

            // leitura de verdade (CPU, RAM, GPU, baterias) e quanto os contadores de GPU pesam
            var sis2 = new Sistema();
            var pr = Process.GetCurrentProcess(); pr.Refresh(); long m0 = pr.PrivateMemorySize64;
            sis2.LerBat = true; sis2.Amostrar(0, true); Thread.Sleep(1000); sis2.Amostrar(1, true);
            pr.Refresh(); long m1 = pr.PrivateMemorySize64;
            var espera = Stopwatch.StartNew();
            while ((!sis2.BateriasLidas || sis2.GpuTemp < 0) && espera.ElapsedMilliseconds < 5000) { Application.DoEvents(); Thread.Sleep(20); }
            sis2.TalvezLiberar(100);
            pr.Refresh(); long m2 = pr.PrivateMemorySize64;
            var bats = new List<string>(); foreach (var b in sis2.Baterias) bats.Add(b.Nome + " " + b.Pct + "%");
            System.IO.File.WriteAllText(System.IO.Path.Combine(pasta, "sistema.txt"), string.Format(
                "CPU {0}% RAM {1}% GPU {2}% {3}C | baterias ({4} ms): {5} | memoria +{6} MB com os contadores de GPU, depois de liberar {7:+0;-0} MB",
                sis2.Cpu, sis2.Ram, sis2.Gpu, sis2.GpuTemp, espera.ElapsedMilliseconds, bats.Count == 0 ? "nenhuma" : string.Join(", ", bats),
                (m1 - m0) / 1048576, (m2 - m0) / 1048576));

            cfg.Estilo = 0; aberta = false; AtualizarAlvo(); foreach (var m in new[] { mW, mH, mY, mA }) { m.X = m.Alvo; m.V = 0; }
            var cr = Stopwatch.StartNew(); for (int i = 0; i < 300; i++) Desenhar();
            System.IO.File.WriteAllText(System.IO.Path.Combine(pasta, "tempo.txt"), (cr.Elapsed.TotalMilliseconds / 300).ToString("0.000") + " ms por quadro (compacta tocando)");
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            hwnd = Handle;
            var t = new Thread(LacoRitmo) { IsBackground = true, Name = "ritmo", Priority = ThreadPriority.AboveNormal };
            t.Start();

            faixa = new Faixa();
            sis.Mudou += () => { if (aberta && pagina == PSis) AtualizarAlvo(); };
            copiados.Mudou += () => { if (aberta && pagina == PCop) AtualizarAlvo(); };
            copiados.PrintNovo += MostrarBolha;
            term.Mudou += () =>
            {
                // vem da thread do comando: junta várias linhas seguidas num redesenho só
                if (Interlocked.Exchange(ref termAvisoPendente, 1) == 1) return;
                try { BeginInvoke((Action)(() => { termAvisoPendente = 0; if (aberta && pagina == PTerm) Pedir(); })); }
                catch { termAvisoPendente = 0; }
            };
            if (cfg.SecCopiados) copiados.Iniciar(this);
            // teste: ILHA_TESTE_GRAVACAO=1 já começa esperando um vídeo novo em Vídeos, sem abrir o gravador
            if (cfg.SecCopiados && Environment.GetEnvironmentVariable("ILHA_TESTE_GRAVACAO") != null) { Capturavel(false); copiados.EsperarGravacao(); }
            sis.LerBat = cfg.SecBaterias;
            copiados.GravacaoPronta += it =>
            {
                gravandoBarra = false;
                Capturavel(true);
                MostrarAviso(GVideo, Color.White, L.T("Gravação salva", "Recording saved"), L.T("está em Copiados", "it's in Clipboard"));
            };
            crono.Acabou += () =>
            {
                MostrarAviso(GTimer, Laranja, L.T("Timer acabou", "Timer done"), Tempo(crono.Duracao));
                aviso.Ate = Agora + 6;
                bumpAte = Agora + 0.4;
                AtualizarAlvo();
            };
            Reposicionar();
            SystemEvents.DisplaySettingsChanged += (a, b) => BeginInvoke((Action)Reposicionar);
            Application.ApplicationExit += (a, b) => { if (faixa != null) faixa.Remover(); };

            midia.Mudou += MidiaMudou;
            midia.Iniciar();

            priv.Mudou += (novosMic, novosCam) =>
            {
                if (novosMic.Count > 0) MostrarAviso(GMic, Laranja, L.T("Microfone ligado", "Microphone on"), string.Join(", ", novosMic));
                else if (novosCam.Count > 0) MostrarAviso(GCam, Verde, L.T("Câmera ligada", "Camera on"), string.Join(", ", novosCam));
                AtualizarAlvo();
            };
            priv.Iniciar();

            eventos.PrimeiroPlano += () =>
            {
                N.SetWindowPos(hwnd, (IntPtr)(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);   // continuar por cima
                proxTela = 0;
            };
            eventos.Notificacao += () =>
            {
                Atividade();
                notif++;
                if (!aberta) bumpAte = Agora + 0.4;
                AtualizarAlvo();
            };
            eventos.Iniciar();

            if (recemInstalada) MostrarAviso(GOk, Color.White, L.T("Ilha Dinâmica instalada", "Ilha Dinâmica installed"), L.T("encoste o mouse no topo para abrir", "rest the mouse at the top to open it"));
            else if (atualizada) MostrarAviso(GOk, Color.White, L.T("Ilha Dinâmica atualizada", "Ilha Dinâmica updated"), L.T("versão ", "version ") + Program.Versao);

            mY.Alvo = 0; mA.Alvo = 1;   // entra descendo
            AtualizarAlvo();
            tPoll.Start();

            var enxugar = new System.Windows.Forms.Timer { Interval = 12000 };
            enxugar.Tick += (a, b) => { enxugar.Stop(); enxugar.Dispose(); N.Enxugar(); };
            var quieta = new System.Windows.Forms.Timer { Interval = 5000 };
            quieta.Tick += (a, b) => TalvezEnxugar();
            quieta.Start();
            var bat = new System.Windows.Forms.Timer { Interval = 4000 };
            bat.Tick += (a, b) => { bat.Interval = 20000; if (!escondidaJogo && cfg.SecBaterias) sis.Preaquecer(); };
            bat.Start();
            enxugar.Start();
        }

        // chamado pelo Program quando outra cópia é aberta
        // L.T("Procurar atualização", "Check for updates") do menu (Atualizador.cs): procura só quando a pessoa pede e, se
        // tiver versão nova, já baixa e instala; a ilha fecha e volta sozinha na versão nova.
        const string GProcurar = "\uE895", GBaixar = "\uE896";
        bool procurandoAtualizacao;

        void ProcurarAtualizacao()
        {
            if (procurandoAtualizacao) return;
            procurandoAtualizacao = true;
            MostrarAviso(GProcurar, Color.White, L.T("Procurando atualização", "Checking for updates"), L.T("versão atual ", "current version ") + Program.Versao);
            Atualizador.Procurar(r => BeginInvoke((Action)(() =>
            {
                if (r.Erro != null) { procurandoAtualizacao = false; MostrarAviso(GInfo, Laranja, L.T("Não deu para procurar", "Couldn't check"), r.Erro); return; }
                if (r.Nova == null) { procurandoAtualizacao = false; MostrarAviso(GOk, Color.White, L.T("A ilha está atualizada", "You're up to date"), L.T("versão ", "version ") + Program.Versao); return; }
                MostrarAviso(GBaixar, Color.White, L.T("Atualizando para a ", "Updating to ") + r.Nova.ToString(3), L.T("a ilha volta sozinha em instantes", "the island restarts in a moment"));
                Atualizador.Baixar(r, erro => BeginInvoke((Action)(() =>
                {
                    procurandoAtualizacao = false;
                    MostrarAviso(GInfo, Laranja, L.T("Não deu para atualizar", "Couldn't update"), erro);
                })));
            })));
        }

        public void JaRodando() { MostrarAviso(GInfo, Color.White, L.T("A ilha já está rodando", "The island is already running"), L.T("encoste o mouse no topo para abrir", "rest the mouse at the top to open it")); }

        // ---------- posição e tela ----------

        void Reposicionar()
        {
            monH = N.MonitorFromPoint(new N.PONTO(0, 0), 1);
            var mi = new N.MONINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(N.MONINFO)) };
            N.GetMonitorInfo(monH, ref mi);
            mon = mi.rcMonitor;
            uint dx = 96, dy;
            try { N.GetDpiForMonitor(monH, 0, out dx, out dy); } catch { }
            s = dx / 96f;
            var dm = new N.DEVMODE { dmSize = (short)System.Runtime.InteropServices.Marshal.SizeOf(typeof(N.DEVMODE)) };
            if (N.EnumDisplaySettings(null, -1, ref dm) && dm.dmDisplayFrequency > 1)   // a ilha fica no monitor principal
                periodoMs = 1000f / Math.Max(30, Math.Min(500, dm.dmDisplayFrequency));

            cw = (int)(460 * s); ch = (int)(220 * s);
            winX = mon.L + (mon.R - mon.L - cw) / 2;
            winY = mon.T;

            LiberarTela();
            IntPtr scr = N.GetDC(IntPtr.Zero);
            var bmi = new N.BMIH { biSize = 40, biWidth = cw, biHeight = -ch, biPlanes = 1, biBitCount = 32 };
            telaBmp = N.CreateDIBSection(scr, ref bmi, 0, out telaBits, IntPtr.Zero, 0);
            telaDC = N.CreateCompatibleDC(scr);
            telaOld = N.SelectObject(telaDC, telaBmp);
            N.ReleaseDC(IntPtr.Zero, scr);
            tela = new Bitmap(cw, ch, cw * 4, PixelFormat.Format32bppPArgb, telaBits);
            g = Graphics.FromImage(tela);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;          // bordas e imagens alinhadas ao pixel
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;   // o texto é sempre sobre o preto opaco
            ultimoDesenho = new RectangleF(0, 0, cw, ch);

            Fontes();
            LimparCapas();
            Bounds = new Rectangle(winX, winY, cw, ch);
            AplicarFaixa();
            Pedir();
        }

        void AplicarFaixa()
        {
            if (faixa == null) return;
            int alt = (int)Math.Ceiling((cfg.Estilo == 0 ? 6 + 32 + 6 : 32 + 2) * s);
            faixa.Aplicar(cfg.ReservarTopo, mon, alt);
        }

        void LiberarTela()
        {
            if (g != null) { g.Dispose(); g = null; }
            if (tela != null) { tela.Dispose(); tela = null; }
            if (telaDC != IntPtr.Zero) { N.SelectObject(telaDC, telaOld); N.DeleteDC(telaDC); telaDC = IntPtr.Zero; }
            if (telaBmp != IntPtr.Zero) { N.DeleteObject(telaBmp); telaBmp = IntPtr.Zero; }
        }

        void Fontes()
        {
            fTit = new Font("Segoe UI Semibold", 14f * s, GraphicsUnit.Pixel);
            fSub = new Font("Segoe UI", 13f * s, GraphicsUnit.Pixel);
            fMini = new Font("Segoe UI", 12f * s, GraphicsUnit.Pixel);
            fRel = new Font("Segoe UI Semilight", 36f * s, GraphicsUnit.Pixel);
            fIco = FonteIcone(16f * s);
            fIcoG = FonteIcone(22f * s);
            fAnel = new Font("Segoe UI Semibold", 12.5f * s, GraphicsUnit.Pixel);
            fCard = new Font("Segoe UI", 11f * s, GraphicsUnit.Pixel);
            fIcoM = FonteIcone(19f * s);
            fIcoP = FonteIcone(10f * s);
            fPulo = new Font("Segoe UI Semibold", 10.5f * s, GraphicsUnit.Pixel);
            bool cascadia = Array.Exists(FontFamily.Families, f => f.Name == "Cascadia Mono");
            fMono = new Font(cascadia ? "Cascadia Mono" : "Consolas", 11.5f * s, GraphicsUnit.Pixel);
            using (var bm = new Bitmap(1, 1))
            using (var gg = Graphics.FromImage(bm))
                monoW = gg.MeasureString(new string('M', 40), fMono, PointF.Empty, sfMono).Width / 40f;
            term.Colunas = (int)((400 - 32 - 14) * s / monoW);
        }

        static Font FonteIcone(float px)
        {
            var f = new Font("Segoe Fluent Icons", px, GraphicsUnit.Pixel);
            if (f.Name == "Segoe Fluent Icons") return f;
            f.Dispose();
            return new Font("Segoe MDL2 Assets", px, GraphicsUnit.Pixel);
        }

        // ---------- estado ----------

        void MidiaMudou(bool trocou)
        {
            if (trocou || midia.Tocando != tocavaAntes) Atividade();   // música nova, play ou pausa
            if (!midia.Tocando && tocavaAntes) pausadoDesde = Agora;
            tocavaAntes = midia.Tocando;
            if (trocou && !primeiraMidia && midia.Titulo.Length > 0)
            {
                // música nova: o nome antigo sai para o lado e o novo entra; a ilha estica de leve e volta
                // título que muda duas vezes seguidas (alguns sites mandam aos pedaços): a animação
                // não recomeça, só o texto novo continua entrando
                if (Agora - trocaEm > 0.5) { tituloAnterior = ultimoTitulo; trocaEm = Agora; }
                if (!aberta && modo == Modo.Midia) bumpAte = Agora + 0.22;
            }
            if (midia.Titulo.Length > 0) ultimoTitulo = midia.Titulo;
            if (!midia.Tem && tinhaMidia) perdeuMidiaEm = Agora;
            tinhaMidia = midia.Tem;
            if (midia.Tem) primeiraMidia = false;
            AtualizarAlvo();
        }

        void MostrarAviso(string glifo, Color cor, string t1, string t2)
        {
            aviso = new Aviso { Glifo = glifo, CorGlifo = cor, T1 = t1, T2 = t2, Ate = Agora + 3.0 };
            AtualizarAlvo();
        }

        // um sumiço curto da sessão (trocando de vídeo, por exemplo) não encolhe a ilha
        bool MidiaVisivel { get { return (midia.Tem && (midia.Tocando || Agora - pausadoDesde < 20)) || Agora - perdeuMidiaEm < 2.5; } }

        int Pontos() { return (priv.Mic.Count > 0 ? 1 : 0) + (priv.Cam.Count > 0 ? 1 : 0) + (notif > 0 ? 1 : 0); }

        void AtualizarAlvo()
        {
            double t = Agora;
            Modo novo; double w, h;
            if (aberta) { novo = Modo.Aberta; TamanhoAberta(out w, out h); }
            else if (aviso != null && t < aviso.Ate) { novo = Modo.Aviso; TamanhoAviso(out w, out h); }
            else if (crono.Andando && cfg.SecTimer) { novo = Modo.Crono; w = 150; h = 32; }
            else if (MidiaVisivel) { novo = Modo.Midia; w = LarguraCompacta(); h = 32; }
            else { novo = Modo.Parada; w = 124; h = 32; }
            if (novo != Modo.Aberta && t < bumpAte) w += novo == Modo.Midia ? Math.Round(w * 0.08) : 20;
            if (novo != modo) { modo = novo; modoDesde = t; fadeAtraso = 0.03; fadeDur = 0.13; hover = -1; atividadeEm = t; }
            if (t < bumpAte) atividadeEm = Math.Max(atividadeEm, t);
            descansando = Descansando(t);
            mH.K = aberta ? 650 : 420;   // aberta: troca de altura entre seções mais rápida

            mW.Alvo = w; mH.Alvo = h;
            bool vazia = cfg.EsconderParada && novo == Modo.Parada && Pontos() == 0;
            if (escondidaJogo)
            {
                mY.K = 260; mY.Z = 1.0; mA.K = 220;
                mY.Alvo = -(h + 20); mA.Alvo = 0;
            }
            else
            {
                mY.K = 300; mY.Z = 0.82;
                mY.Alvo = 0;
                mA.Alvo = vazia && !aberta ? 0 : (fantasma && !aberta ? 0.12 : (descansando ? OpacidadeDescanso : 1));
                // clarear sozinha é devagar (~0,8 s); voltar ao normal, mouse em cima ou abrir é rápido
                mA.K = descansando && !fantasma && mA.Alvo > 0 ? 45 : 600;
                if (!janelaVisivel) { N.ShowWindow(hwnd, 4); janelaVisivel = true; }
            }
            tSeg.Enabled = aberta;
            int iv = aberta && pagina == PTimer && !crono.ModoTimer && crono.CronoAndando ? 100 : 250;
            if (tCrono.Interval != iv) tCrono.Interval = iv;
            if (tCrono.Enabled != crono.Andando) tCrono.Enabled = crono.Andando;
            Pedir();
        }

        // o timer/cronômetro andando: confere o fim e redesenha (só o número muda)
        void TickCrono()
        {
            crono.Verificar();
            if (!crono.Andando) { AtualizarAlvo(); return; }
            if (janelaVisivel && (modo == Modo.Crono || (aberta && pagina == PTimer))) Pedir();
            if (bolha != null) AtualizarBolha();
        }

        // Arrastar para outro programa. Parar em cima de um app na barra de tarefas deve trazer a janela
        // dele (como no arrastar do Explorer). A barra tenta, mas o Windows nega porque quem tem o mouse é a
        // ilha, e o botão só pisca de laranja. Então, só enquanto o arrastar dura, a ilha escuta esse piscar
        // (gancho do shell) e traz ela mesma a janela, uma vez por janela.
        static readonly int WM_SHELLHOOK = N.RegisterWindowMessage("SHELLHOOK");
        IntPtr trazida;

        void Arrastar(object d)
        {
            trazida = IntPtr.Zero;
            bool gancho = N.RegisterShellHookWindow(hwnd);
            try { DoDragDrop(d, DragDropEffects.Copy); }
            finally { if (gancho) N.DeregisterShellHookWindow(hwnd); }
        }

        void TrazerDaBarra(IntPtr janela)
        {
            // uma tentativa por janela: a tentativa que falha também faz piscar, e isso não pode virar laço
            if (janela == IntPtr.Zero || janela == trazida || janela == N.GetForegroundWindow()) return;
            N.PONTO p; N.GetCursorPos(out p);
            if (!NaBarra(p, "Shell_TrayWnd") && !NaBarra(p, "Shell_SecondaryTrayWnd")) return;   // outro app piscando por outro motivo
            trazida = janela;
            // quem pode trocar a janela da frente é o app que já está na frente: a ilha se junta por um
            // instante à fila de entrada dele, troca, e se separa
            IntPtr fg = N.GetForegroundWindow();
            uint pid, tFg = fg != IntPtr.Zero ? N.GetWindowThreadProcessId(fg, out pid) : 0, eu = N.GetCurrentThreadId();
            bool junto = tFg != 0 && tFg != eu && N.AttachThreadInput(eu, tFg, true);
            try
            {
                if (N.IsIconic(janela)) N.ShowWindow(janela, 9);   // SW_RESTORE
                N.BringWindowToTop(janela);
                N.SetForegroundWindow(janela);
            }
            finally { if (junto) N.AttachThreadInput(eu, tFg, false); }
            bool ok = N.GetForegroundWindow() == janela;
            if (!ok)
            {
                // não deu: pelo menos não deixa o botão piscando de laranja para sempre
                var f = new N.FLASHWINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(N.FLASHWINFO)), hwnd = janela, flags = 0 };
                N.FlashWindowEx(ref f);
            }
        }

        static bool NaBarra(N.PONTO p, string classe)
        {
            IntPtr b = N.FindWindow(classe, null);
            N.RECT r;
            return b != IntPtr.Zero && N.GetWindowRect(b, out r) && p.X >= r.L && p.X < r.R && p.Y >= r.T && p.Y < r.B;
        }


        // ---------- bolinha do print ----------
        // Print novo: a ponta direita da ilha se solta como uma gota e vira uma bolinha com a miniatura.
        // Arrastar a bolinha leva o arquivo; clicar abre. Some depois de 5 s (o mouse em cima segura),
        // voltando para dentro da ilha. Só existe enquanto aparece: nada fica rodando para isso.
        void MostrarBolha(ItemCopiado it)
        {
            if (!cfg.BolhaPrint || !cfg.SecCopiados || escondidaJogo || it == null || it.Base == null) return;
            bolha = it; bolhaAte = Agora + 5;
            if (mB.X < 0.05) { mB.X = 0; mB.V = 0; }
            AtualizarBolha();
        }

        void AtualizarBolha()
        {
            // um aviso na ilha (música nova, microfone...) esconde a bolinha: o tempo dela só corre depois
            if (bolha != null && !aberta && modo == Modo.Aviso) bolhaAte = Math.Max(bolhaAte, Agora + 3);
            bool mostra = bolha != null && !aberta && !escondidaJogo && modo != Modo.Aviso && Agora < bolhaAte;
            if (aberta && mB.X > 0) { mB.X = 0; mB.V = 0; }
            double alvo = mostra ? 1 : 0;
            if (mB.Alvo != alvo) { mB.Alvo = alvo; Pedir(); }
            // enquanto a bolinha está fora, a janela aceita o mouse (o transparente em volta continua deixando passar)
            bool clicavel = mostra && !aberta;
            if (!aberta && clicavel != bolhaClicavel) { Atravessar(!clicavel); bolhaClicavel = clicavel; }
        }

        void LimparBolha()
        {
            bolha = null; bolhaR = RectangleF.Empty; bolhaApertada = false;
            if (!aberta && bolhaClicavel) { Atravessar(true); bolhaClicavel = false; }
        }

        // A bolinha é um pedaço da própria ilha (Desenhar já encolheu r por CorteBolha):
        //  - flutuante: sai andando de dentro da ponta direita, da altura exata da ilha, presa por um pescoço
        //    que afina até soltar; a ilha cede metade do espaço encolhendo;
        //  - colada: fica parada onde era a ponta e a ilha recua para a esquerda revelando ela. É 4 px mais
        //    baixa que a ilha e centrada na altura dela (não encosta no topo da tela) e fica a 5 px do corpo,
        //    por baixo da curvinha do canto, para parecer presa à ilha.
        bool BolhaColada { get { return cfg.Estilo == 1; } }
        float DiametroBolha(RectangleF r) { return Math.Max(24 * s, Math.Min(40 * s, r.Height)) - (BolhaColada ? 4 * s : 0); }
        float VaoBolha { get { return (BolhaColada ? 5 : 7) * s; } }
        float CedeIlha { get { return BolhaColada ? 1f : 0.5f; } }   // quanto do espaço a ilha cede; o resto a gota anda
        float CorteBolha(RectangleF r) { return bolha != null && !aberta && mB.X > 0.001 ? (DiametroBolha(r) + VaoBolha) * CedeIlha * (float)Math.Min(1.06, mB.X) : 0; }

        void DesenharBolha(RectangleF r, float aba, float direitaOriginal, bool gota)
        {
            double pr = mB.X;
            if (bolha == null || aberta || pr <= 0.001) { bolhaR = RectangleF.Empty; return; }
            bool colada = BolhaColada;
            float R = r.Height / 2, D = DiametroBolha(r), rb = D / 2, borda = r.Right;
            float cy = r.Y + R;   // no meio da altura da ilha (na colada sobram 2 px em cima e embaixo)
            // flutuante: de dentro da ponta até 7 px da ilha encolhida; colada: parada onde a ponta terminava
            float x1 = colada ? direitaOriginal - rb : direitaOriginal - (D + VaoBolha) * CedeIlha + VaoBolha + rb;
            float x0 = colada ? x1 : direitaOriginal - rb;
            float cx = x0 + (float)pr * (x1 - x0);
            // estica um pouco na direção em que anda enquanto se solta (só a que anda), sem passar da altura da ilha
            float estica = colada ? 1 : 1 + 0.16f * (float)Math.Sin(Math.PI * Math.Max(0, Math.Min(1, pr)));
            var g0 = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
            var po = g.PixelOffsetMode; g.PixelOffsetMode = PixelOffsetMode.HighQuality;   // o mesmo nas duas camadas: centros iguais
            if (gota)
                using (var b = new SolidBrush(Color.Black))
                {
                    // o "pescoço" que liga a gota à ilha enquanto elas estão perto (afina até soltar, antes do vão final)
                    float vao = cx - rb * estica - borda, solta = VaoBolha * 0.7f;
                    if (vao < solta)
                    {
                        float t = Math.Max(0, Math.Min(1, 1 - vao / solta));
                        float yc = cy;
                        float xa = borda - R * 0.35f, xb = cx - rb * 0.3f, ha = R * 0.8f, hb = rb * 0.8f / estica;
                        float meio = (xa + xb) / 2, hn = Math.Min(ha, hb) * (0.25f + 0.75f * t * t);
                        using (var p = new GraphicsPath())
                        {
                            p.AddBezier(xa, yc - ha, meio, yc - hn, meio, yc - hn, xb, cy - hb);
                            p.AddLine(xb, cy - hb, xb, cy + hb);
                            p.AddBezier(xb, cy + hb, meio, yc + hn, meio, yc + hn, xa, yc + ha);
                            p.CloseFigure();
                            g.FillPath(b, p);
                        }
                    }
                    g.FillEllipse(b, cx - rb * estica, cy - rb / estica, rb * 2 * estica, rb * 2 / estica);
                }
            // miniatura num círculo com o mesmo centro, em coordenadas fracionárias (sem arredondar para o pixel);
            // na colada ela aparece mais tarde, quando a ilha já recuou de cima dela
            double ca = Math.Max(0, Math.Min(1, (pr - (colada ? 0.6 : 0.45)) / 0.4));
            if (!gota && ca > 0 && bolha.Base != null)
            {
                float d = Math.Max(1, D - 6 * s);
                var src = bolha.Base;
                using (var ia = new ImageAttributes())
                {
                    ia.SetColorMatrix(new ColorMatrix { Matrix33 = (float)ca });
                    using (var tb = new TextureBrush(src, new Rectangle(0, 0, src.Width, src.Height), ia))
                    {
                        tb.WrapMode = WrapMode.Clamp;
                        tb.TranslateTransform(cx - d / 2, cy - d / 2);
                        tb.ScaleTransform(d / src.Width, d / src.Height);
                        g.FillEllipse(tb, cx - d / 2, cy - d / 2, d, d);
                    }
                }
            }
            g.SmoothingMode = g0; g.PixelOffsetMode = po;
            bolhaR = pr > 0.6 ? new RectangleF(cx - rb - 3 * s, cy - rb - 3 * s, rb * 2 + 6 * s, rb * 2 + 6 * s) : RectangleF.Empty;
        }

        List<int> Paginas()
        {
            var l = new List<int> { PAgora };
            if (cfg.SecCopiados) l.Add(PCop);
            if (cfg.SecUso || cfg.SecBaterias) l.Add(PSis);
            if (cfg.SecTimer) l.Add(PTimer);
            if (cfg.SecTerminal) l.Add(PTerm);
            return l;
        }

        // liga/desliga o trabalho de cada seção conforme o menu L.T("Seções", "Sections")
        void AplicarSecoes()
        {
            if (cfg.SecCopiados && !copiados.Ativo) copiados.Iniciar(this);
            else if (!cfg.SecCopiados && copiados.Ativo) copiados.Parar();
            sis.LerBat = cfg.SecBaterias;
            if (cfg.SecBaterias) sis.Preaquecer(); else sis.EsquecerBaterias();
            if (!cfg.SecUso) sis.TalvezLiberar(double.MaxValue);   // fecha os contadores de GPU na hora
            if (!cfg.SecTimer) { crono.TimerZerar(); crono.CronoZerar(); }
            if (!cfg.SecTerminal) { term.Parar(); term.Limpar(); termEntrada = ""; termCursor = 0; }
            if (!Paginas().Contains(pagina)) { pagina = PAgora; dirPag = 0; }
            mPag.X = mPag.Alvo = Math.Max(0, Paginas().IndexOf(pagina)); mPag.V = 0;
            AtualizarAlvo();
            N.Enxugar();
        }

        // ilha fechada tocando: só a capa redonda e o equalizador, do mesmo tamanho do timer andando.
        // O nome da música fica para a ilha aberta.
        double LarguraCompacta() { return 150; }

        void TamanhoAberta(out double w, out double h)
        {
            if (pagina == PCop) { w = 400; h = copiados.Itens.Count > 0 ? 126 : 100; return; }
            if (pagina == PSis)
            {
                w = 400; h = 42 + (cfg.SecUso ? 76 : 0) + (cfg.SecBaterias ? 26 * Math.Max(1, Math.Min(4, sis.Baterias.Count)) : 0) + 16;
                return;
            }
            if (pagina == PTimer) { w = 400; h = crono.ModoTimer ? 142 : 104; return; }
            if (pagina == PTerm) { w = 400; h = 200; return; }
            if (midia.Tem) { w = 400; h = midia.TemTempo || cfg.PlayerAberto == 1 ? 166 : 136; return; }
            int linhas = (priv.Mic.Count > 0 ? 1 : 0) + (priv.Cam.Count > 0 ? 1 : 0) + (notif > 0 ? 1 : 0);
            w = 320; h = 100 + linhas * 26;
        }

        void TamanhoAviso(out double w, out double h)
        {
            var a = aviso;
            float t1 = Medir(a.T1, fTit) / s, t2 = string.IsNullOrEmpty(a.T2) ? 0 : Medir(a.T2, fSub) / s;
            if (a.DuasLinhas) { h = 56; w = 10 + 38 + 12 + Math.Max(t1, t2) + 22; }
            else { h = 38; w = 16 + 20 + 10 + t1 + (t2 > 0 ? 6 + t2 : 0) + 20; }
            w = Math.Max(200, Math.Min(400, w));
        }

        float Medir(string t, Font f)
        {
            if (string.IsNullOrEmpty(t)) return 0;
            return g.MeasureString(t, f, PointF.Empty, StringFormat.GenericTypographic).Width;
        }

        // ---------- vigia (mouse, tela cheia, tempos) ----------

        void Vigiar()
        {
            double t = Agora;
            if (!(aberta && pagina == PSis)) sis.TalvezLiberar(t);

            if (t >= proxTela)
            {
                proxTela = t + 0.8;
                bool cheia = TelaCheia();
                if (cheia != escondidaJogo)
                {
                    escondidaJogo = cheia;
                    if (cheia) { aberta = false; fantasma = false; Atravessar(true); }
                    AtualizarAlvo();
                }
            }

            if (aviso != null && t >= aviso.Ate) { aviso = null; AtualizarAlvo(); }
            if (Descansando(t) != descansando) AtualizarAlvo();
            if (foraDaCaptura && !copiados.EsperandoGravacao) { Capturavel(true); gravandoBarra = false; }
            if (bumpAte > 0 && t >= bumpAte) { bumpAte = 0; AtualizarAlvo(); }
            if (modo == Modo.Midia && !MidiaVisivel) AtualizarAlvo();

            N.PONTO p; N.GetCursorPos(out p);
            if (bolha != null)
            {
                // mouse em cima segura a bolinha; acabou o tempo, ela volta para dentro da ilha
                if (bolhaR.Contains(p.X - winX, p.Y - winY) || bolhaApertada || bolhaArrastando) bolhaAte = Math.Max(bolhaAte, t + 1.2);
                AtualizarBolha();
                // escondida por um aviso ou pela ilha aberta ela só espera; some de vez quando o tempo acaba
                if (mB.Alvo == 0 && mB.X < 0.01 && t >= bolhaAte) LimparBolha();
            }
            bool perto = p.Y < winY + ch + 120 * s && p.X > winX - 120 * s && p.X < winX + cw + 120 * s;
            tPoll.Interval = perto ? 30 : 150;
            if (escondidaJogo) { naBorda = -1; return; }

            RectangleF r = RetanguloAlvo();
            r.Offset(winX, winY);
            if (!aberta)
            {
                bool botao = (N.GetAsyncKeyState(0x01) & 0x8000) != 0 || (N.GetAsyncKeyState(0x02) & 0x8000) != 0;
                bool borda = p.Y <= mon.T + 1 && p.X >= r.X - 6 * s && p.X <= r.Right + 6 * s;
                var sobre = r; sobre.Inflate(3 * s, 3 * s);
                bool fant = sobre.Contains(p.X, p.Y) && !borda && !(bolha != null && bolhaR.Contains(p.X - winX, p.Y - winY));
                if (fant != fantasma) { fantasma = fant; AtualizarAlvo(); }

                if (borda && !botao)
                {
                    if (naBorda < 0) naBorda = t;
                    else if (t - naBorda >= 0.22) Abrir();
                }
                else naBorda = -1;
            }
            else
            {
                r.Inflate(16 * s, 16 * s);
                if (!r.Contains(p.X, p.Y) && !menuAberto && !arrastando && !arrastandoBarra && !termFocado && !arrastandoSel && !arrastandoEnt)
                {
                    if (saindo < 0) saindo = t;
                    else if (t - saindo >= 0.25) Fechar();
                }
                else saindo = -1;
            }
        }

        void Abrir()
        {
            aberta = true; fantasma = false; naBorda = -1; saindo = -1; abertaDesde = Agora; dirPag = 0;
            // abre de novo na seção onde estava (a primeira só se aquela foi desligada)
            var lista = Paginas(); if (!lista.Contains(pagina)) pagina = PAgora;
            mPag.X = mPag.Alvo = Math.Max(0, lista.IndexOf(pagina)); mPag.V = 0;
            if (pagina == PSis) sis.Amostrar(Agora, cfg.SecUso);
            Atravessar(false);
            AtualizarAlvo();
        }

        // a ilha some das gravações de tela enquanto uma gravação que ela mesma abriu está rolando
        void Capturavel(bool sim)
        {
            if (foraDaCaptura == !sim) return;
            foraDaCaptura = !sim;
            try { N.SetWindowDisplayAffinity(hwnd, sim ? 0u : 0x11u); } catch { }
        }

        void IniciarGravacao()
        {
            int tipo = tipoGravador;
            if (tipo == Gravador.Nenhum) return;
            Fechar();
            if (tipo == Gravador.BarraDeJogo && gravandoBarra)
            {
                gravandoBarra = false;   // Barra de Jogo: o mesmo atalho para a gravação
                Gravador.Abrir(tipo);
                return;
            }
            Capturavel(false);
            copiados.EsperarGravacao();
            if (tipo == Gravador.BarraDeJogo) gravandoBarra = true;
            var t = new System.Windows.Forms.Timer { Interval = 150 };   // deixa a ilha fechar antes
            t.Tick += (a, b) => { t.Stop(); t.Dispose(); Gravador.Abrir(tipo); };
            t.Start();
        }

        void Fechar()
        {
            SoltarTeclado();
            Atividade();   // acabou de usar: fica normal mais uns segundos antes de clarear
            sis.TalvezLiberar(double.MaxValue);   // fecha os contadores de GPU e devolve a memória já ao fechar
            aberta = false; saindo = -1; dirPag = 0; apertado = -1;   // a seção fica guardada para a próxima abertura
            if (Agora - abertaDesde > 0.6) notif = 0;   // viu a bolinha: some
            Atravessar(true); bolhaClicavel = false;
            Cursor = Cursors.Default;
            AtualizarAlvo();
        }

        void Atravessar(bool sim)
        {
            int ex = N.GetWindowLong(hwnd, N.GWL_EXSTYLE);
            ex = sim ? ex | N.WS_EX_TRANSPARENT : ex & ~N.WS_EX_TRANSPARENT;
            N.SetWindowLong(hwnd, N.GWL_EXSTYLE, ex);
        }

        // Jogo ou vídeo em tela cheia no monitor da ilha.
        bool TelaCheia()
        {
            IntPtr fg = N.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == hwnd) return false;
            string cl = N.Classe(fg);
            if (cl == "Progman" || cl == "WorkerW" || cl == "Shell_TrayWnd" || cl == "Shell_SecondaryTrayWnd" ||
                cl == "Windows.UI.Core.CoreWindow" || cl == "XamlExplorerHostIslandWindow") return false;
            uint pid; N.GetWindowThreadProcessId(fg, out pid);
            if (pid == meuPid) return false;
            if (N.MonitorFromWindow(fg, 2) != monH) return false;

            int st;
            if (N.SHQueryUserNotificationState(out st) == 0 && st == 3) return true;   // Direct3D em tela cheia exclusiva

            N.RECT r; if (!N.GetWindowRect(fg, out r)) return false;
            bool cobre = r.L <= mon.L && r.T <= mon.T && r.R >= mon.R && r.B >= mon.B;
            if (!cobre) return false;
            int estilo = N.GetWindowLong(fg, N.GWL_STYLE);
            if (N.IsZoomed(fg) && (estilo & N.WS_CAPTION) == N.WS_CAPTION) return false;   // janela maximizada normal
            return true;
        }

        // ---------- mouse ----------

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!aberta)
            {
                // bolinha do print: arrastar leva o arquivo para onde soltar
                bool sobre = bolha != null && bolhaR.Contains(e.X, e.Y);
                Cursor = sobre ? Cursors.Hand : Cursors.Default;
                if (bolhaApertada && e.Button == MouseButtons.Left && !arrastando &&
                    (Math.Abs(e.X - bolhaApertoEm.X) > SystemInformation.DragSize.Width || Math.Abs(e.Y - bolhaApertoEm.Y) > SystemInformation.DragSize.Height))
                {
                    bolhaApertada = false;
                    var d = bolha != null ? copiados.Dados(bolha) : null;
                    if (d != null)
                    {
                        // enquanto arrasta (passando pela barra de tarefas, trocando de janela) a bolinha espera no lugar
                        arrastando = true; bolhaArrastando = true;
                        try { Arrastar(d); } catch { }
                        arrastando = false; bolhaArrastando = false;
                    }
                    bolhaAte = 0; AtualizarBolha();
                }
                return;
            }
            if (arrastandoEnt) { int c2 = ColEntrada(e.X); if (c2 != termCursor) { termCursor = c2; Pedir(); } return; }
            if (arrastandoSel)
            {
                int l, c;
                if (PosEm(e.X, e.Y, true, out l, out c) && (l != selB || c != selBC)) { selB = l; selBC = c; selMoveu = true; Pedir(); }
                return;
            }
            if (arrastandoBarra) { barraFr = FracaoBarra(e.X); Pedir(); return; }
            bool sb = barraHit.Contains(e.X, e.Y);
            if (sb != sobreBarra) { sobreBarra = sb; Cursor = sb ? Cursors.Hand : Cursors.Default; Pedir(); }
            int h = -1;
            for (int i = 0; i < btnR.Count; i++) if (btnR[i].Contains(e.X, e.Y)) { h = i; break; }
            if (h != hover) { hover = h; Cursor = h >= 0 || sobreBarra ? Cursors.Hand : Cursors.Default; Pedir(); }

            // arrastar um copiado para outro programa
            if (e.Button == MouseButtons.Left && apertado >= 0 && !arrastando && btnItem.ContainsKey(apertado) &&
                (Math.Abs(e.X - apertadoEm.X) > SystemInformation.DragSize.Width || Math.Abs(e.Y - apertadoEm.Y) > SystemInformation.DragSize.Height))
            {
                var it = btnItem[apertado];
                apertado = -1;
                var d = copiados.Dados(it);
                if (d == null) return;
                arrastando = true;
                try { Arrastar(d); } catch { }
                arrastando = false;
            }
        }

        protected override void OnMouseLeave(EventArgs e) { if (hover != -1 || sobreBarra) { hover = -1; sobreBarra = false; Pedir(); } }

        float FracaoBarra(int x) { return barraR.Width > 0 ? Math.Max(0, Math.Min(1, (x - barraR.X) / barraR.Width)) : 0; }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            apertado = -1;
            if (!aberta && bolha != null && e.Button == MouseButtons.Left && bolhaR.Contains(e.X, e.Y)) { bolhaApertada = true; bolhaApertoEm = e.Location; return; }
            if (!aberta || e.Button != MouseButtons.Left) return;
            if (barraHit.Contains(e.X, e.Y)) { arrastandoBarra = true; barraFr = FracaoBarra(e.X); Pedir(); return; }
            for (int i = 0; i < btnR.Count; i++) if (btnR[i].Contains(e.X, e.Y)) { apertado = i; apertadoEm = e.Location; break; }
            if (pagina == PTerm && apertado < 0)
            {
                FocarTerminal();
                AcenderCursor();
                if (termCaixaR.Contains(e.X, e.Y) && !term.Rodando)
                {
                    LimparSelecao();
                    if (Agora - entDuploEm < SystemInformation.DoubleClickTime / 1000.0) { entDuploEm = -10; entAncora = 0; termCursor = termEntrada.Length; }   // triplo: tudo
                    else { termCursor = ColEntrada(e.X); entAncora = termCursor; arrastandoEnt = true; }
                    Pedir();
                    return;
                }
                entAncora = -1;
                int l, c;
                bool naSaida = PosEm(e.X, e.Y, false, out l, out c);
                // terceiro clique logo depois do duplo: a linha inteira
                if (naSaida && Agora - ultimoDuplo < SystemInformation.DoubleClickTime / 1000.0 &&
                    Math.Abs(e.X - ondeDuplo.X) < 6 && Math.Abs(e.Y - ondeDuplo.Y) < 6)
                {
                    ultimoDuplo = -10;
                    SelecionarLinha(l);
                    arrastandoSel = false;
                }
                else
                {
                    selA = selB = naSaida ? l : -1; selAC = selBC = c; arrastandoSel = naSaida; selMoveu = false;
                }
                Pedir();
            }
        }

        // posição (linha absoluta, coluna) do texto da saída em (x, y). presa = o mouse saiu da área
        // arrastando: encosta na primeira/última linha e no começo/fim
        bool PosEm(float x, float y, bool presa, out int linha, out int col)
        {
            linha = -1; col = 0;
            int l = LinhaEm(y, presa);
            if (l < 0) return false;
            int i = l - termPrimeira;
            if (i < 0 || i >= termVis.Count) return false;
            var tl = termVis[i];
            float tx = termX0 + (tl.Tipo == 2 ? monoW * 2 : 0);
            col = (int)Math.Round((x - tx) / monoW);
            if (presa && y < termTopoY) col = 0;
            if (presa && y >= termTopoY + termVisiveis * termLh) col = tl.Texto.Length;
            col = Math.Max(0, Math.Min(tl.Texto.Length, col));
            linha = l;
            return true;
        }

        bool TemSelecao { get { return selA >= 0 && selB >= 0 && (selA != selB || selAC != selBC); } }

        void OrdemSel(out int l0, out int c0, out int l1, out int c1)
        {
            bool antes = selA < selB || (selA == selB && selAC <= selBC);
            l0 = antes ? selA : selB; c0 = antes ? selAC : selBC;
            l1 = antes ? selB : selA; c1 = antes ? selBC : selAC;
        }

        void LimparSelecao() { selA = selB = -1; selAC = selBC = 0; }

        // linha inteira (com os pedaços de cima e de baixo, se ela foi quebrada)
        void SelecionarLinha(int l)
        {
            int base_; var linhas = term.Copia(out base_);
            int i = l - base_, de = i, ate = i;
            if (i < 0 || i >= linhas.Count) return;
            while (de > 0 && linhas[de].Continua) de--;
            while (ate + 1 < linhas.Count && linhas[ate + 1].Continua) ate++;
            selA = de + base_; selAC = 0; selB = ate + base_; selBC = linhas[ate].Texto.Length;
        }

        static bool Separa(char ch) { return char.IsWhiteSpace(ch) || "\"'`()[]{}<>|;,".IndexOf(ch) >= 0; }

        // linha da saída do terminal na altura y (índice absoluto); presa = encosta nas pontas quando o
        // mouse sai da área arrastando
        int LinhaEm(float y, bool presa)
        {
            if (termVisiveis <= 0 || termLh <= 0) return -1;
            if (!presa && !termSaidaR.Contains(termSaidaR.X + 1, y)) return -1;
            int row = (int)Math.Floor((y - termTopoY) / termLh);
            if (presa) row = Math.Max(0, Math.Min(termVisiveis - 1, row));
            else if (row < 0 || row >= termVisiveis) return -1;
            return termPrimeira + row;
        }

        void CopiarSelecao()
        {
            if (!TemSelecao) return;
            int l0, c0, l1, c1; OrdemSel(out l0, out c0, out l1, out c1);
            string t = term.Texto(l0, c0, l1, c1);
            LimparSelecao();
            CopiarTexto(t);
            Pedir();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (!aberta || pagina != PTerm || e.Button != MouseButtons.Left) return;
            if (termCaixaR.Contains(e.X, e.Y))
            {
                // clique duplo na caixa: a palavra digitada
                int k = ColEntrada(e.X), a = k, z = k;
                string te = termEntrada;
                if (a == te.Length && a > 0) a = z = a - 1;
                while (a > 0 && !Separa(te[a - 1])) a--;
                while (z < te.Length && !Separa(te[z])) z++;
                if (z > a) { entAncora = a; termCursor = z; }
                arrastandoEnt = false; entDuploEm = Agora;
                Pedir();
                return;
            }
            int l, c;
            if (!PosEm(e.X, e.Y, false, out l, out c)) return;
            // clique duplo: a palavra (um caminho, um número, um nome); separa em espaço e pontuação de código
            string t = termVis[l - termPrimeira].Texto;
            int de = Math.Min(c, t.Length), ate = de;
            if (de < t.Length && Separa(t[de]) && (de == 0 || Separa(t[de - 1]))) return;
            if (de == t.Length || Separa(t[de])) de = ate = Math.Max(0, de - 1);
            while (de > 0 && !Separa(t[de - 1])) de--;
            while (ate < t.Length && !Separa(t[ate])) ate++;
            selA = selB = l; selAC = de; selBC = ate; arrastandoSel = false;
            ultimoDuplo = Agora; ondeDuplo = e.Location;
            Pedir();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!aberta)
            {
                // clique na bolinha (sem arrastar): abre o print
                if (bolhaApertada && bolha != null && bolhaR.Contains(e.X, e.Y))
                {
                    var it = bolha;
                    ThreadPool.QueueUserWorkItem(_ => { it.Pronto.WaitOne(3000); try { Process.Start(it.Caminho); } catch { } });
                    bolhaAte = 0; AtualizarBolha();
                }
                bolhaApertada = false;
                return;
            }
            if (arrastandoEnt) { arrastandoEnt = false; if (entAncora == termCursor) entAncora = -1; Pedir(); return; }
            if (arrastandoSel) { arrastandoSel = false; if (!selMoveu) LimparSelecao(); Pedir(); return; }
            if (e.Button == MouseButtons.Right && pagina == PTerm && TemSelecao) { CopiarSelecao(); return; }   // como no Terminal do Windows
            if (e.Button == MouseButtons.Right) { Menu_(); return; }
            if (e.Button != MouseButtons.Left) return;
            if (arrastandoBarra)
            {
                arrastandoBarra = false;
                midia.Buscar(TimeSpan.FromSeconds(midia.Duracao.TotalSeconds * barraFr));
                Pedir();
                return;
            }
            int i = apertado; apertado = -1;
            if (i >= 0 && i < btnR.Count && btnR[i].Contains(e.X, e.Y)) { var a = btnA[i]; a(); Pedir(); }
        }

        // rodinha: troca de seção (um "degrau" por vez, com uma trava curta para não pular várias)
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (!aberta) return;
            if (pagina == PTerm && termFocado)   // digitando: a rodinha rola a saída (Esc solta o teclado)
            {
                termRolagem = Math.Max(0, termRolagem + (e.Delta > 0 ? 3 : -3));
                Pedir();
                return;
            }
            double t = Agora;
            if (t - rodaUltima > 0.25) rodaAcum = 0;
            rodaUltima = t;
            rodaAcum += e.Delta;
            if (Math.Abs(rodaAcum) < 100 || t < rodaTravaAte) return;
            int d = rodaAcum < 0 ? 1 : -1;
            rodaAcum = 0; rodaTravaAte = t + 0.12;
            var lista = Paginas();
            int idx = Math.Max(0, lista.IndexOf(pagina));
            if (lista.Count < 2) { mH.V += d * 70; Pedir(); return; }   // uma seção só: só um quique
            int ni = (idx + d + lista.Count) % lista.Count;   // dá a volta: da primeira para a última e vice-versa
            pagina = lista[ni]; dirPag = d; mPag.Alvo = ni; modoDesde = t; fadeAtraso = 0; fadeDur = 0.09; hover = -1; apertado = -1; sobreBarra = false; barraHit = RectangleF.Empty;
            if (pagina == PSis) sis.Amostrar(t, cfg.SecUso);
            AtualizarAlvo();
        }

        void Menu_()
        {
            var m = CriarMenu();
            menuAberto = true;
            m.Closed += (a, b) => { menuAberto = false; BeginInvoke((Action)(() => m.Dispose())); };
            m.Show(Cursor.Position);
        }

        // Menu do botão direito, em grupos: Aparência, Conteúdo (Seções e Player) e Sistema.
        // Chaves e escolhas mudam na hora e deixam o menu aberto; as ações fecham.
        ContextMenuStrip CriarMenu()
        {
            float k = DeviceDpi / 96f;
            int ic = (int)(24 * k);
            var m = new ContextMenuStrip();
            bool manter = false;
            ToolStripDropDownClosingEventHandler segura = (a, ev) => { if (manter && ev.CloseReason == ToolStripDropDownCloseReason.ItemClicked) ev.Cancel = true; };
            Action<ToolStripDropDownMenu> preparar = d =>
            {
                d.Renderer = new MenuIlha(); d.ShowImageMargin = true; d.ShowCheckMargin = false; d.Font = MenuIlha.Normal;
                d.ImageScalingSize = new Size(ic, ic); d.Padding = new Padding(0, (int)(5 * k), 0, (int)(5 * k));
                d.DropShadowEnabled = !MenuIlha.Win11;
                d.Closing += segura;
                d.Opening += (a, ev) => MenuIlha.Arredondar(d);
            };
            preparar(m);
            Action ficar = () => { manter = true; BeginInvoke((Action)(() => manter = false)); };
            Func<string, string, int, ToolStripMenuItem> item = (texto, glifo, tipo) =>
            {
                var it = new ToolStripMenuItem(texto) { Tag = new Marca { Glifo = glifo, Tipo = tipo }, Padding = new Padding(0, (int)(4 * k), 0, (int)(4 * k)) };
                if (tipo == 1 || tipo == 2) it.ShortcutKeyDisplayString = "\u2003\u2003\u2003";   // espaço da chave / do ✓
                return it;
            };
            Func<string, ToolStripMenuItem> grupo = t => new ToolStripMenuItem(t.ToUpperInvariant())
            {
                Enabled = false, Tag = new Marca { Tipo = 3 }, Padding = new Padding(0, (int)(6 * k), 0, 0)
            };
            Func<string, string, Func<bool>, Action<bool>, ToolStripMenuItem> chave = (texto, glifo, ler, gravar) =>
            {
                var it = item(texto, glifo, 1); it.Checked = ler();
                it.Click += (a, b) => { ficar(); gravar(!ler()); it.Checked = ler(); if (it.Owner != null) it.Owner.Invalidate(); };
                return it;
            };
            Action<ToolStripItemCollection, string[], string[], int[], Func<int>, Action<int>> escolhas = (destino, textos, glifos, valores, ler, gravar) =>
            {
                var lista = new List<ToolStripMenuItem>();
                for (int i = 0; i < textos.Length; i++)
                {
                    int v = valores[i];
                    var it = item(textos[i], glifos != null ? glifos[i] : null, 2); it.Checked = ler() == v;
                    it.Click += (a, b) => { ficar(); gravar(v); foreach (var x in lista) x.Checked = x == it; if (it.Owner != null) it.Owner.Invalidate(); };
                    lista.Add(it); destino.Add(it);
                }
            };
            Func<string, string, ToolStripMenuItem> submenu = (texto, glifo) =>
            {
                var it = item(texto, glifo, 0);
                preparar((ToolStripDropDownMenu)it.DropDown);
                return it;
            };

            var cab = new ToolStripMenuItem(Program.NomeBonito) { Enabled = false, Tag = new Marca { Tipo = 4, Direita = Program.Versao }, Padding = new Padding(0, (int)(4 * k), 0, (int)(4 * k)) };
            m.Items.Add(cab);
            m.Items.Add(new ToolStripSeparator());

            // Aparência
            m.Items.Add(grupo(L.T("Aparência", "Appearance")));
            escolhas(m.Items, new[] { L.T("Ilha flutuante", "Floating island"), L.T("Colada no topo", "Docked to the top") }, new[] { "\uE7FB", "\uE737" },
                new[] { 0, 1 }, () => cfg.Estilo, v => { cfg.Estilo = v; cfg.Salvar(); AplicarFaixa(); AtualizarAlvo(); });
            m.Items.Add(chave(L.T("Reservar espaço no topo", "Reserve space at the top"), "\uE9A6", () => cfg.ReservarTopo,
                v => { cfg.ReservarTopo = v; cfg.Salvar(); AplicarFaixa(); }));
            m.Items.Add(chave(L.T("Translúcida quando parada", "Fade when idle"), "\uE81E", () => cfg.Translucida,
                v => { cfg.Translucida = v; cfg.Salvar(); Atividade(); AtualizarAlvo(); }));
            m.Items.Add(chave(L.T("Esconder quando não houver nada", "Hide when there's nothing to show"), "\uE7B3", () => cfg.EsconderParada,
                v => { cfg.EsconderParada = v; cfg.Salvar(); AtualizarAlvo(); }));

            // Conteúdo: Seções
            m.Items.Add(grupo(L.T("Conteúdo", "Content")));
            var secoes = submenu(L.T("Seções", "Sections"), "\uECAA");
            var sd = secoes.DropDownItems;
            sd.Add(grupo(L.T("Na ilha aberta", "In the open island")));
            ToolStripMenuItem grv = null;
            sd.Add(chave(L.T("Copiados", "Clipboard"), "\uE77F", () => cfg.SecCopiados,
                v => { cfg.SecCopiados = v; cfg.Salvar(); AplicarSecoes(); foreach (ToolStripItem x in secoes.DropDownItems) if (x.Tag is Marca && ((Marca)x.Tag).Glifo != null && (((Marca)x.Tag).Glifo == "\uE7F4" || ((Marca)x.Tag).Glifo == "\uE8B9")) x.Enabled = v; }));
            sd.Add(chave(L.T("Uso do PC", "PC usage"), "\uE9D9", () => cfg.SecUso, v => { cfg.SecUso = v; cfg.Salvar(); AplicarSecoes(); }));
            sd.Add(chave(L.T("Bateria dos dispositivos", "Device batteries"), "\uE7F6", () => cfg.SecBaterias, v => { cfg.SecBaterias = v; cfg.Salvar(); AplicarSecoes(); }));
            sd.Add(chave(L.T("Timer e cronômetro", "Timer and stopwatch"), "\uE916", () => cfg.SecTimer, v => { cfg.SecTimer = v; cfg.Salvar(); AplicarSecoes(); }));
            sd.Add(chave(L.T("Terminal (PowerShell)", "Terminal (PowerShell)"), "\uE756", () => cfg.SecTerminal, v => { cfg.SecTerminal = v; cfg.Salvar(); AplicarSecoes(); }));
            sd.Add(grupo(L.T("Em Copiados", "In Clipboard")));
            grv = chave(L.T("Botão de gravar tela", "Screen record button"), "\uE7F4", () => cfg.Gravar && tipoGravador != Gravador.Nenhum, v =>
            {
                if (v)
                {
                    if (tipoGravador == Gravador.Nenhum)
                    {
                        MessageBox.Show(L.T("Este Windows não tem um gravador de tela que a ilha consiga usar.", "This Windows has no screen recorder the island can use."), Program.NomeBonito, MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    if (tipoGravador == Gravador.BarraDeJogo && MessageBox.Show(
                        L.T("Este PC não tem a gravação da Ferramenta de Captura (ela é do Windows 11).\n\nA ilha vai usar a Barra de Jogo do Windows (Win+Alt+R). Ela grava a janela que estiver na frente, sem escolher um pedaço da tela, e precisa estar ligada em Configurações > Jogos > Xbox Game Bar. Para parar a gravação, clique no botão de novo.\n\nLigar mesmo assim?",
                        "This PC doesn't have Snipping Tool recording (it's a Windows 11 feature).\n\nThe island will use the Xbox Game Bar (Win+Alt+R). It records the window in front, without picking an area, and it has to be turned on in Settings > Gaming > Xbox Game Bar. To stop recording, click the button again.\n\nTurn it on anyway?"),
                        Program.NomeBonito, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
                }
                cfg.Gravar = v; cfg.Salvar();
                if (!cfg.Gravar) { copiados.PararGravacao(); gravandoBarra = false; }
                AtualizarAlvo();
            });
            grv.Enabled = cfg.SecCopiados;
            sd.Add(grv);
            var bol = chave(L.T("Bolinha ao tirar print", "Bubble when taking a screenshot"), "\uE8B9", () => cfg.BolhaPrint, v => { cfg.BolhaPrint = v; cfg.Salvar(); if (!v) { bolhaAte = 0; AtualizarBolha(); } });
            bol.Enabled = cfg.SecCopiados;
            sd.Add(bol);
            m.Items.Add(secoes);

            // Conteúdo: Player
            var player = submenu(L.T("Player", "Player"), "\uE8D6");
            var pd = player.DropDownItems;
            pd.Add(grupo(L.T("Aberto", "Open")));
            escolhas(pd, new[] { L.T("Inteiro", "Full"), L.T("Metade, com calendário", "Half, with a calendar"), L.T("Capa de fundo", "Cover as background") },
                new[] { "\uE8A1", "\uE8A0", "\uE8B9" }, new[] { 0, 1, 2 }, () => cfg.PlayerAberto, v => { cfg.PlayerAberto = v; cfg.Salvar(); AtualizarAlvo(); });
            var pulos = new string[Config.OpcoesPulo.Length];
            for (int i = 0; i < pulos.Length; i++) pulos[i] = Config.OpcoesPulo[i] + L.T(" segundos", " seconds");
            pd.Add(grupo(L.T("Pular para trás", "Skip back")));
            escolhas(pd, pulos, null, Config.OpcoesPulo, () => cfg.PularVolta, v => { cfg.PularVolta = v; cfg.Salvar(); AtualizarAlvo(); });
            pd.Add(grupo(L.T("Pular para frente", "Skip forward")));
            escolhas(pd, pulos, null, Config.OpcoesPulo, () => cfg.PularFrente, v => { cfg.PularFrente = v; cfg.Salvar(); AtualizarAlvo(); });
            m.Items.Add(player);

            // Sistema
            m.Items.Add(grupo(L.T("Sistema", "System")));
            m.Items.Add(chave(L.T("Iniciar com o Windows", "Start with Windows"), "\uE7E8", () => Config.IniciaComWindows, v => Config.IniciaComWindows = v));
            var atu = item(L.T("Procurar atualização", "Check for updates"), "\uE895", 0);
            atu.Enabled = !procurandoAtualizacao;
            atu.Click += (a, b) => ProcurarAtualizacao();
            var des = item(L.T("Desinstalar…", "Uninstall…"), "\uE74D", 0);
            des.Enabled = Program.Instalada;
            des.Click += (a, b) => { try { Process.Start(Application.ExecutablePath, "--desinstalar"); } catch { } };
            var sair = item(L.T("Sair", "Quit"), "\uE8BB", 0);
            sair.Click += (a, b) => Application.Exit();
            m.Items.AddRange(new ToolStripItem[] { atu, des, new ToolStripSeparator(), sair });
            return m;
        }

        // retratos: o menu e os submenus desenhados num PNG, sem abrir na tela
        void RetratoMenu(string pasta)
        {
            var m = CriarMenu();
            var lista = new List<ToolStripDropDown> { m };
            foreach (ToolStripItem it in m.Items) { var mi = it as ToolStripMenuItem; if (mi != null && mi.HasDropDownItems) lista.Add(mi.DropDown); }
            int n = 0;
            foreach (var d in lista)
            {
                d.PerformLayout();
                var tam = d.GetPreferredSize(Size.Empty);
                d.Size = tam;
                using (var bmp = new Bitmap(tam.Width, tam.Height))
                {
                    d.DrawToBitmap(bmp, new Rectangle(Point.Empty, tam));
                    bmp.Save(System.IO.Path.Combine(pasta, "26_menu_" + (n++) + ".png"), ImageFormat.Png);
                }
            }
            m.Dispose();
        }

        // ---------- ritmo e animação ----------

        // Thread que só marca o tempo e avisa a janela. O ritmo vem de um timer de alta resolução na
        // frequência do monitor, com horário fixo para cada quadro (não acumula atraso). O DwmFlush
        // ficou só de reserva: em monitor de taxa variável (G-Sync/FreeSync) ou com dois monitores
        // de frequências diferentes ele entrega quadros fora de ritmo (5 ms, 21 ms, 5 ms...), e a
        // animação parecia travada mesmo com cada quadro custando 0,3 ms.
        volatile float periodoMs = 1000f / 60;

        void LacoRitmo()
        {
            IntPtr timer = IntPtr.Zero;
            try { timer = N.CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 2, 0x1F0003); } catch { }
            var relogio = Stopwatch.StartNew();
            double alvo = 0;
            while (true)
            {
                int r = ritmo;
                if (r == 0) { acordar.WaitOne(); alvo = relogio.Elapsed.TotalMilliseconds; continue; }
                if (r == 1)
                {
                    if (timer == IntPtr.Zero) { if (N.DwmFlush() != 0) Thread.Sleep(6); }
                    else
                    {
                        double per = periodoMs, agora = relogio.Elapsed.TotalMilliseconds;
                        alvo += per;
                        if (alvo < agora - per || alvo > agora + 2 * per) alvo = agora + per;   // atrasou demais: recomeça o compasso
                        long falta = -(long)((alvo - agora) * 10000);
                        if (falta < 0 && N.SetWaitableTimer(timer, ref falta, 0, IntPtr.Zero, IntPtr.Zero, false))
                            N.WaitForSingleObject(timer, 100);
                    }
                }
                else { acordar.WaitOne(33); alvo = relogio.Elapsed.TotalMilliseconds; }
                if (Interlocked.Exchange(ref pendente, 1) == 0)
                    if (!N.PostMessage(hwnd, WM_QUADRO, IntPtr.Zero, IntPtr.Zero)) pendente = 0;
            }
        }

        void Pedir()
        {
            if (ritmo == 1) return;
            if (ritmo == 0) ultimo = Agora;
            ritmo = 1;
            acordar.Set();
        }

        // depuração (ILHA_DEBUG): tempo entre quadros e custo de cada um, em %TEMP%\ilha_quadros.txt
        static readonly bool depurar = Environment.GetEnvironmentVariable("ILHA_DEBUG") != null;
        readonly List<string> quadrosLog = new List<string>();

        void Quadro()
        {
            double t = Agora, dt = Math.Min(1 / 30.0, Math.Max(0.0005, t - ultimo));
            double intervalo = (t - ultimo) * 1000;
            ultimo = t;
            bool mov = false;
            mov |= mW.Passo(dt);
            mov |= mH.Passo(dt);
            mov |= mY.Passo(dt);
            mov |= mA.Passo(dt);
            mov |= mPag.Passo(dt);
            mov |= mB.Passo(dt);
            bool fade = t - modoDesde < fadeAtraso + fadeDur + 0.02 || (modo == Modo.Midia && t - trocaEm < 0.55);
            bool eq = (modo == Modo.Midia || (modo == Modo.Aberta && pagina == PAgora)) && midia.Tocando && mA.X > 0.01;
            if (aberta && pagina == PCop && copiados.Itens.Exists(i => i.CopiadoAte > t)) eq = true;   // o "✓" precisa sumir
            var custo = depurar ? Stopwatch.StartNew() : null;
            Desenhar();
            if (depurar)
            {
                quadrosLog.Add(string.Format(CultureInfo.InvariantCulture, "{0:0.000} {1,6:0.00} {2,6:0.00} {3} W{4:0} H{5:0}", t, intervalo, custo.Elapsed.TotalMilliseconds, modo, mW.X, mH.X));
                if (!(mov || fade) && quadrosLog.Count > 0)
                    try { System.IO.File.AppendAllLines(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ilha_quadros.txt"), quadrosLog); quadrosLog.Clear(); } catch { }
            }
            if (escondidaJogo && !mov && mA.X <= 0.002 && janelaVisivel)
            {
                N.ShowWindow(hwnd, 0); janelaVisivel = false;
                N.Enxugar();
            }
            ritmo = (mov || fade) ? 1 : (eq ? 2 : 0);
            if (mov || fade || aberta) movidaEm = t;
        }

        // Devolve ao Windows a memória que a ilha pegou para animar, depois que ela fica fechada e quieta
        // por 15 s (de novo a cada minuto, se o equalizador continuar desenhando). Sem isso, o que ela
        // usou numa abertura ficava contado como dela até ligar ou desligar uma seção.
        double movidaEm, enxugadaEm = -1;
        void TalvezEnxugar()
        {
            double t = Agora;
            if (aberta || ritmo == 1 || t - movidaEm < 15) return;
            if (enxugadaEm > movidaEm && !(ritmo == 2 && t - enxugadaEm > 60)) return;
            N.Enxugar(); enxugadaEm = t;
        }

        // ---------- desenho ----------

        RectangleF Retangulo(double w, double h, double y)
        {
            float W = (float)w * s, H = (float)h * s;
            return new RectangleF((cw - W) / 2f, TopoIlha + (float)y * s, W, H);
        }
        RectangleF RetanguloAtual() { return Retangulo(mW.X, mH.X, mY.X); }
        RectangleF RetanguloAlvo() { return Retangulo(mW.Alvo, mH.Alvo, mY.Alvo); }

        void Desenhar()
        {
            if (g == null) return;
            g.CompositingMode = CompositingMode.SourceCopy;
            var limpa = ultimoDesenho; limpa.Inflate(4, 4);
            using (var b = new SolidBrush(Color.Transparent)) g.FillRectangle(b, limpa);
            g.CompositingMode = CompositingMode.SourceOver;
            btnR.Clear(); btnA.Clear();

            var r = RetanguloAtual();
            bool colada = cfg.Estilo == 1;
            float aba = colada ? AbaColada(r) : 0;
            ultimoDesenho = RectangleF.Inflate(r, aba, 0);
            if (bolha != null && mB.X > 0.001) ultimoDesenho = RectangleF.Union(ultimoDesenho, new RectangleF(r.X, r.Y - 4 * s, r.Width + aba + 60 * s, r.Height + 8 * s));
            float direitaOriginal = r.Right, corte = CorteBolha(r);
            if (corte > 0) r.Width = Math.Max(r.Height, r.Width - corte);   // o corpo recua: a ponta virou a bolinha
            if (r.Width > 2 && r.Height > 2 && r.Bottom > 0)
            {
                float raio = Math.Min(r.Height / 2f, 34 * s);
                using (var path = colada ? Colada(r, raio, aba) : Pilula(r, raio, false))
                {
                    using (var b = new SolidBrush(Color.Black)) g.FillPath(b, path);
                    DesenharBolha(r, aba, direitaOriginal, true);   // a gota preta fica embaixo do conteúdo da ilha
                    double ca = Math.Max(0, Math.Min(1, (Agora - modoDesde - fadeAtraso) / fadeDur));
                    ca = 1 - (1 - ca) * (1 - ca);
                    if (ca > 0)
                    {
                        g.SetClip(path);
                        // ao abrir (ou chegar um aviso), o conteúdo cresce de 95% a 100% enquanto aparece,
                        // a partir do topo da ilha, em vez de só surgir
                        bool cresce = ca < 1 && fadeAtraso > 0 && (modo == Modo.Aberta || modo == Modo.Aviso);
                        if (cresce)
                        {
                            float k = (float)(0.95 + 0.05 * ca), ox = r.X + r.Width / 2, oy = r.Y;
                            g.TranslateTransform(ox, oy); g.ScaleTransform(k, k); g.TranslateTransform(-ox, -oy);
                        }
                        switch (modo)
                        {
                            case Modo.Parada: Pontinhos(r.Right - 14 * s, r.Y + r.Height / 2, ca); break;
                            case Modo.Midia: Compacta(r, ca); break;
                            case Modo.Crono: CompactaCrono(r, ca); break;
                            case Modo.Aviso: DesenharAviso(r, ca); break;
                            case Modo.Aberta: DesenharAberta(r, ca); break;
                        }
                        if (cresce) g.ResetTransform();
                        g.ResetClip();
                    }
                }
                DesenharBolha(r, aba, direitaOriginal, false);   // e a miniatura por cima
            }

            IntPtr scr = N.GetDC(IntPtr.Zero);
            var pos = new N.PONTO(winX, winY); var tam = new N.TAM(cw, ch); var zero = new N.PONTO(0, 0);
            var bl = new N.BLEND { Op = 0, Flags = 0, Alpha = (byte)Math.Max(0, Math.Min(255, Math.Round(mA.X * 255))), Format = 1 };
            N.UpdateLayeredWindow(hwnd, scr, ref pos, ref tam, telaDC, ref zero, 0, ref bl, 2);
            N.ReleaseDC(IntPtr.Zero, scr);
        }

        // colada no topo: as pontas de cima abrem numa curva para fora, como se a ilha saísse da
        // borda da tela (curva menor fechada, um pouco maior aberta)
        float AbaColada(RectangleF r) { return Math.Max(6 * s, Math.Min(12 * s, r.Height * 0.25f)); }

        static GraphicsPath Colada(RectangleF r, float raio, float aba)
        {
            raio = Math.Max(0.5f, Math.Min(raio, Math.Min(r.Width, r.Height - aba) / 2f));
            float d = raio * 2, f = aba;
            var p = new GraphicsPath();
            p.AddLine(r.X - f, r.Y - 2, r.Right + f, r.Y - 2);
            p.AddLine(r.Right + f, r.Y - 2, r.Right + f, r.Y);
            p.AddArc(r.Right, r.Y, 2 * f, 2 * f, 270, -90);        // curva côncava: da borda da tela para o lado da ilha
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.AddArc(r.X - 2 * f, r.Y, 2 * f, 2 * f, 0, -90);
            p.CloseFigure();
            return p;
        }

        static GraphicsPath Pilula(RectangleF r, float raio, bool topoReto)
        {
            raio = Math.Max(0.5f, Math.Min(raio, Math.Min(r.Width, r.Height) / 2f));
            float d = raio * 2;
            var p = new GraphicsPath();
            if (topoReto)
            {
                p.AddLine(r.X, r.Y - 2, r.Right, r.Y - 2);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            }
            else
            {
                p.AddArc(r.X, r.Y, d, d, 180, 90);
                p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            }
            p.CloseFigure();
            return p;
        }

        static Color A(Color c, double a) { return Color.FromArgb((int)Math.Round(c.A * Math.Max(0, Math.Min(1, a))), c); }
        static float Px(float v) { return (float)Math.Round(v); }

        // texto sempre em pixel inteiro (o ClearType fica nítido e não "treme" com a animação)
        void Texto(string t, Font f, Color c, RectangleF r, StringFormat sf)
        {
            if (string.IsNullOrEmpty(t) || r.Width <= 2) return;
            var rr = new RectangleF(Px(r.X), Px(r.Y), Px(r.Width), Px(r.Height));
            g.PixelOffsetMode = PixelOffsetMode.None;
            using (var b = new SolidBrush(c)) g.DrawString(t, f, b, rr, sf);
            g.PixelOffsetMode = PixelOffsetMode.Half;
        }

        // bolinhas: laranja = microfone, verde = câmera, branca = notificação
        float Pontinhos(float direita, float cy, double ca)
        {
            float x = direita, rad = 3.5f * s;
            var cores = new List<Color>();
            if (notif > 0) cores.Add(Color.White);
            if (priv.Cam.Count > 0) cores.Add(Verde);
            if (priv.Mic.Count > 0) cores.Add(Laranja);
            foreach (var c in cores)
            {
                using (var b = new SolidBrush(A(c, ca))) g.FillEllipse(b, x - rad * 2, cy - rad, rad * 2, rad * 2);
                x -= rad * 2 + 5 * s;
            }
            return x;
        }

        double Onda(int i)
        {
            double t = Agora;
            double[] f1 = { 7.1, 9.3, 6.2, 8.4 }, f2 = { 2.3, 3.1, 1.7, 2.9 }, ph = { 0, 1.7, 3.1, 4.6 };
            double v = 0.5 + 0.5 * Math.Sin(t * f1[i] + ph[i]);
            v *= 0.55 + 0.45 * Math.Sin(t * f2[i] + ph[i] * 1.3);
            return 0.25 + 0.75 * Math.Abs(v);
        }

        void Equalizador(float cx, float cy, float altura, double ca)
        {
            float lb = 3f * s, gap = 2.5f * s, total = 4 * lb + 3 * gap;
            float x = Px(cx - total / 2);
            var cor = midia.Tocando ? midia.Cor : CinzaEsc;
            using (var b = new SolidBrush(A(cor, ca)))
                for (int i = 0; i < 4; i++)
                {
                    float hh = midia.Tocando ? (float)(altura * Onda(i)) : 3.5f * s;
                    hh = Math.Max(lb, hh);
                    using (var p = Pilula(new RectangleF(x, cy - hh / 2, lb, hh), lb / 2, false)) g.FillPath(b, p);
                    x += lb + gap;
                }
        }

        void Capa(float x, float y, float lado, float raio, double ca)
        {
            int px = (int)Math.Round(lado);
            int ix = (int)Math.Round(x), iy = (int)Math.Round(y);
            Bitmap bmp = null;
            if (midia.Capa != null)
            {
                if (!ReferenceEquals(capaFonte, midia.Capa)) { LimparCapas(); capaFonte = midia.Capa; }
                int chave = px * 1000 + (int)raio;
                if (!capaCache.TryGetValue(chave, out bmp))
                {
                    bmp = new Bitmap(px, px, PixelFormat.Format32bppPArgb);
                    using (var esc = new Bitmap(px, px, PixelFormat.Format32bppPArgb))
                    {
                        using (var ge = Graphics.FromImage(esc))
                        using (var ia = new ImageAttributes())
                        {
                            ge.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            ge.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            ge.CompositingQuality = CompositingQuality.HighQuality;
                            ia.SetWrapMode(WrapMode.TileFlipXY);
                            ge.DrawImage(midia.Capa, new Rectangle(0, 0, px, px), 0, 0, midia.Capa.Width, midia.Capa.Height, GraphicsUnit.Pixel, ia);
                        }
                        using (var gg = Graphics.FromImage(bmp))
                        using (var tb = new TextureBrush(esc))
                        using (var p = Pilula(new RectangleF(0, 0, px, px), raio, false))
                        {
                            gg.SmoothingMode = SmoothingMode.AntiAlias;
                            gg.PixelOffsetMode = PixelOffsetMode.Half;
                            gg.FillPath(tb, p);
                        }
                    }
                    capaCache[chave] = bmp;
                }
            }
            if (bmp != null)
            {
                var iq = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;   // 1:1, sem reamostrar
                if (ca >= 0.999) g.DrawImage(bmp, new Rectangle(ix, iy, px, px), 0, 0, px, px, GraphicsUnit.Pixel);
                else
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetColorMatrix(new ColorMatrix { Matrix33 = (float)ca });
                        g.DrawImage(bmp, new Rectangle(ix, iy, px, px), 0, 0, px, px, GraphicsUnit.Pixel, ia);
                    }
                g.InterpolationMode = iq;
            }
            else
            {
                using (var p = Pilula(new RectangleF(ix, iy, px, px), raio, false))
                using (var b = new SolidBrush(A(Color.FromArgb(40, 40, 44), ca))) g.FillPath(b, p);
                Texto(GMusica, lado > 30 * s ? fIcoG : fIco, A(Cinza, ca), new RectangleF(ix, iy, px, px), sfC);
            }
        }

        void LimparCapas()
        {
            foreach (var b in capaCache.Values) b.Dispose();
            capaCache.Clear();
            if (capaFundo != null) { capaFundo.Dispose(); capaFundo = null; }
            capaFonte = null;
        }

        void Compacta(RectangleF r, double ca)
        {
            // música nova: a capa nova aparece por cima da antiga (o tamanho não muda)
            double capaA = Math.Max(0, Math.Min(1, (Agora - trocaEm) / 0.35));
            // capa redonda e concêntrica com a ponta da ilha (mesma folga em cima, embaixo e do lado)
            float ins = 5 * s, a = Px(r.Height - 2 * ins);
            Capa(r.X + ins, r.Y + (r.Height - a) / 2, a, a / 2, ca * (0.35 + 0.65 * capaA));
            float ex = r.Right - r.Height / 2 - 1 * s;
            Equalizador(ex, r.Y + r.Height / 2, 14 * s, ca);
            Pontinhos(ex - 17 * s, r.Y + r.Height / 2, ca);
        }

        // timer ou cronômetro andando com a ilha fechada
        void CompactaCrono(RectangleF r, double ca)
        {
            float cy = r.Y + r.Height / 2;
            Texto(GTimer, fIco, A(Laranja, ca), new RectangleF(r.X + 7 * s, r.Y, 24 * s, r.Height), sfC);
            string t = CronoCurto();
            float tw = Medir(t, fTit);
            Texto(t, fTit, A(Laranja, ca), new RectangleF(r.X, r.Y, r.Width - 15 * s, r.Height), sfD);
            Pontinhos(r.Right - 15 * s - tw - 10 * s, cy, ca);
        }

        string CronoCurto() { return crono.TimerAndando ? TempoTimer(crono.Restante) : Tempo(crono.Decorrido); }
        static string TempoTimer(TimeSpan r) { return Tempo(TimeSpan.FromSeconds(Math.Ceiling(r.TotalSeconds - 0.001))); }

        void DesenharAviso(RectangleF r, double ca)
        {
            var a = aviso; if (a == null) return;
            float cy = r.Y + r.Height / 2;
            if (a.DuasLinhas)
            {
                float lado = 38 * s, x = r.X + 9 * s;
                if (a.UsaCapa) Capa(x, cy - lado / 2, lado, lado / 2, ca);   // concêntrica com a ponta da ilha
                float tx = x + lado + 12 * s, tw = r.Right - tx - 20 * s;
                Texto(a.T1, fTit, A(Color.White, ca), new RectangleF(tx, cy - 20 * s, tw, 20 * s), sfE);
                Texto(a.T2, fSub, A(Cinza, ca), new RectangleF(tx, cy + 0 * s, tw, 19 * s), sfE);
            }
            else
            {
                float x = r.X + 16 * s;
                Texto(a.Glifo, fIco, A(a.CorGlifo, ca), new RectangleF(x, r.Y, 20 * s, r.Height), sfC);
                float tx = x + 28 * s;
                float w1 = Medir(a.T1, fTit);
                float lim = r.Right - 16 * s;
                Texto(a.T1, fTit, A(Color.White, ca), new RectangleF(tx, r.Y, Math.Min(w1 + 8 * s, lim - tx), r.Height), sfE);
                float t2x = tx + w1 + 6 * s;
                if (t2x < lim) Texto(a.T2, fSub, A(Cinza, ca), new RectangleF(t2x, r.Y + 0.5f * s, lim - t2x, r.Height), sfE);
            }
        }

        void Botao(RectangleF hit, Action acao, bool habilitado, Action<Color> desenho, double ca)
        {
            int idx = btnR.Count;
            if (habilitado) { btnR.Add(hit); btnA.Add(acao); }
            else { btnR.Add(RectangleF.Empty); btnA.Add(() => { }); }
            if (habilitado && hover == idx)
                using (var b = new SolidBrush(A(Color.FromArgb(30, 255, 255, 255), ca))) g.FillEllipse(b, hit);
            desenho(A(habilitado ? Color.White : CinzaEsc, ca));
        }

        void DesenharAberta(RectangleF r, double ca)
        {
            btnItem.Clear();
            float off = (float)Math.Round(dirPag * 14 * s * (1 - ca));   // a seção nova entra deslizando
            var st = g.Save();
            g.TranslateTransform(0, off);
            if (pagina != PAgora) { barraHit = RectangleF.Empty; sobreBarra = false; }
            switch (pagina)
            {
                case PCop: DesenharCopiados(r, ca); break;
                case PSis: DesenharSistema(r, ca); break;
                case PTimer: DesenharTimer(r, ca); break;
                case PTerm: DesenharTerminal(r, ca); break;
                default: if (!midia.Tem) AbertaRelogio(r, ca); else if (cfg.PlayerAberto == 1) AbertaMidiaDividida(r, ca); else if (cfg.PlayerAberto == 2 && midia.Capa != null) AbertaMidiaFundo(r, ca); else AbertaMidia(r, ca); break;
            }
            g.Restore(st);

            // indicador de seção: um trilho fino na direita com um marcador que desliza até a seção atual
            // (um elemento só, com qualquer número de seções). Na troca, o marcador estica um pouco no movimento.
            var lista = Paginas();
            if (lista.Count < 2) return;
            int n = lista.Count;
            float lw = 3 * s, trilho = Math.Min(44 * s, r.Height - 40 * s), x = r.Right - 9 * s - lw / 2, y0 = r.Y + (r.Height - trilho) / 2;
            float mk = Math.Max(7 * s, trilho / n);
            double pos = Math.Max(-0.3, Math.Min(n - 0.7, mPag.X));
            float estica = (float)Math.Min(mk * 0.8, Math.Abs(mPag.V) * 1.6 * s);
            float my = y0 + (float)(pos / (n - 1)) * (trilho - mk) - (mPag.V < 0 ? estica : 0);
            using (var b = new SolidBrush(Color.FromArgb(38, 255, 255, 255)))
            using (var pa = Pilula(new RectangleF(x, y0, lw, trilho), lw / 2, false)) g.FillPath(b, pa);
            var mr = RectangleF.Intersect(new RectangleF(x, my, lw, mk + estica), new RectangleF(x, y0, lw, trilho));
            if (mr.Height > 0)
                using (var b = new SolidBrush(Color.FromArgb(230, 255, 255, 255)))
                using (var pa = Pilula(mr, lw / 2, false)) g.FillPath(b, pa);
        }

        static Bitmap Recortar(Bitmap src, int px, float raio)
        {
            var bmp = new Bitmap(px, px, PixelFormat.Format32bppPArgb);
            using (var esc = new Bitmap(px, px, PixelFormat.Format32bppPArgb))
            {
                using (var ge = Graphics.FromImage(esc))
                using (var ia = new ImageAttributes())
                {
                    ge.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    ge.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    ia.SetWrapMode(WrapMode.TileFlipXY);
                    ge.DrawImage(src, new Rectangle(0, 0, px, px), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
                }
                using (var gg = Graphics.FromImage(bmp))
                using (var tb = new TextureBrush(esc))
                using (var p = Pilula(new RectangleF(0, 0, px, px), raio, false))
                {
                    gg.SmoothingMode = SmoothingMode.AntiAlias;
                    gg.PixelOffsetMode = PixelOffsetMode.Half;
                    gg.FillPath(tb, p);
                }
            }
            return bmp;
        }

        void Imagem(Bitmap bmp, int x, int y, double ca)
        {
            var iq = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            if (ca >= 0.999) g.DrawImage(bmp, new Rectangle(x, y, bmp.Width, bmp.Height), 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel);
            else
                using (var ia = new ImageAttributes())
                {
                    ia.SetColorMatrix(new ColorMatrix { Matrix33 = (float)ca });
                    g.DrawImage(bmp, new Rectangle(x, y, bmp.Width, bmp.Height), 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, ia);
                }
            g.InterpolationMode = iq;
        }

        static string Resumo(string t)
        {
            t = t.Trim().Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
            while (t.Contains("  ")) t = t.Replace("  ", " ");
            return t.Length > 140 ? t.Substring(0, 140) : t;
        }

        // Cabeçalho das seções (Copiados, Sistema): título numa faixa de 22 px a 14 px do topo, com 16 px
        // de margem dos lados, a mesma do player. Os cards seguem a regra das curvas paralelas do player:
        // curva do card = curva da ilha (34) - margem (16) = 18, e a mesma margem de 16 embaixo.
        RectangleF Cabecalho(RectangleF r, float largura) { return new RectangleF(r.X + 16 * s, r.Y + 14 * s, largura, 22 * s); }

        void DesenharCopiados(RectangleF r, double ca)
        {
            float p = 16 * s;
            Texto(L.T("Copiados", "Clipboard"), fTit, A(Color.White, ca), Cabecalho(r, 200 * s), sfE);
            BotaoGravar(r, ca);
            var itens = copiados.Itens;
            if (itens.Count == 0)
            {
                Texto(L.T("Copie um texto ou tire um print (Win+Shift+S)", "Copy some text or take a screenshot (Win+Shift+S)"), fSub, A(Cinza, ca), new RectangleF(r.X + p, r.Y + 40 * s, r.Width - 2 * p - 10 * s, r.Height - 40 * s - p), sfC);
                return;
            }
            if (!(cfg.Gravar && tipoGravador != Gravador.Nenhum))
                Texto(L.T("clique copia · arraste para soltar", "click to copy · drag to drop"), fMini, A(CinzaEsc, ca), new RectangleF(r.X, r.Y + 14 * s, r.Width - p - 10 * s, 22 * s), sfD);
            float lado = 64 * s, gap = (r.Width - 2 * p - 10 * s - 5 * lado) / 4f, y = r.Bottom - p - lado, rc0 = 18 * s;
            for (int i = 0; i < Math.Min(5, itens.Count); i++)
            {
                var it = itens[i];
                var rc = new RectangleF(Px(r.X + p + i * (lado + gap)), Px(y), Px(lado), Px(lado));
                int idx = btnR.Count;
                btnR.Add(rc);
                btnA.Add(() => { copiados.Copiar(it); it.CopiadoAte = Agora + 0.9; });
                btnItem[idx] = it;
                using (var pa = Pilula(rc, rc0, false))
                {
                    if ((it.Imagem || it.Video) && it.Base != null)
                    {
                        int px = (int)rc.Width, chave = px * 1000 + (int)rc0;
                        Bitmap b;
                        if (!it.Cache.TryGetValue(chave, out b)) { b = Recortar(it.Base, px, rc0); it.Cache[chave] = b; }
                        Imagem(b, (int)rc.X, (int)rc.Y, ca);
                        if (it.Video) SeloVideo(rc, ca);
                    }
                    else if (it.Video)
                    {
                        using (var b = new SolidBrush(A(Color.FromArgb(30, 30, 33), ca))) g.FillPath(b, pa);
                        SeloVideo(rc, ca);
                    }
                    else
                    {
                        using (var b = new SolidBrush(A(Color.FromArgb(30, 30, 33), ca))) g.FillPath(b, pa);
                        var tr = rc; tr.Inflate(-8 * s, -7 * s);   // longe das curvas maiores
                        Texto(Resumo(it.Texto ?? ""), fCard, A(Color.FromArgb(222, 222, 228), ca), tr, sfM);
                    }
                    if (hover == idx) using (var pen = new Pen(A(Color.FromArgb(120, 255, 255, 255), ca), 1.5f * s)) g.DrawPath(pen, pa);
                    if (Agora < it.CopiadoAte)
                    {
                        using (var b = new SolidBrush(A(Color.FromArgb(175, 0, 0, 0), ca))) g.FillPath(b, pa);
                        Texto(GOk, fIcoG, A(Color.White, ca), rc, sfC);
                    }
                }
            }
        }

        // bolinha escura com "play" no meio do card de vídeo
        void SeloVideo(RectangleF rc, double ca)
        {
            float cx = rc.X + rc.Width / 2, cy = rc.Y + rc.Height / 2, rd = 13 * s;
            using (var b = new SolidBrush(A(Color.FromArgb(150, 0, 0, 0), ca))) g.FillEllipse(b, cx - rd, cy - rd, rd * 2, rd * 2);
            Play(cx + 1.5f * s, cy, 11 * s, A(Color.White, ca));
        }

        void BotaoGravar(RectangleF r, double ca)
        {
            if (!cfg.Gravar || tipoGravador == Gravador.Nenhum) return;
            string rot = gravandoBarra ? L.T("Parar gravação", "Stop recording") : L.T("Gravar tela", "Record screen");
            float bw = Medir(rot, fMini) + 34 * s, bh = 24 * s;
            var rc = new RectangleF(Px(r.Right - 26 * s - bw), Px(r.Y + 13 * s), Px(bw), Px(bh));   // centro na linha do título
            int idx = btnR.Count; btnR.Add(rc); btnA.Add(IniciarGravacao);
            using (var b = new SolidBrush(A(hover == idx ? Color.FromArgb(52, 52, 56) : Color.FromArgb(36, 36, 40), ca)))
            using (var pa = Pilula(rc, bh / 2, false)) g.FillPath(b, pa);
            float rd = 4 * s, dx = rc.X + 13 * s, cy = rc.Y + bh / 2;
            using (var b = new SolidBrush(A(Vermelho, ca)))
                if (gravandoBarra) g.FillRectangle(b, dx - rd, cy - rd, rd * 2, rd * 2);
                else g.FillEllipse(b, dx - rd, cy - rd, rd * 2, rd * 2);
            Texto(rot, fMini, A(Color.White, ca), new RectangleF(rc.X + 23 * s, rc.Y, bw - 25 * s, bh), sfE);
        }

        void Anel(float cx, float cy, float d, int valor, bool temp, double ca)
        {
            float esp = 4.5f * s;
            var rc = new RectangleF(cx - d / 2 + esp / 2, cy - d / 2 + esp / 2, d - esp, d - esp);
            using (var pen = new Pen(A(Color.FromArgb(46, 46, 50), ca), esp)) g.DrawEllipse(pen, rc);
            if (valor >= 0)
            {
                float fr = temp ? (valor - 25) / 70f : valor / 100f;
                fr = Math.Max(0.015f, Math.Min(1, fr));
                Color c = temp ? (valor >= 83 ? Vermelho : valor >= 72 ? Laranja : Color.White) : (valor >= 90 ? Laranja : Color.White);
                using (var pen = new Pen(A(c, ca), esp) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(pen, rc, -90, fr * 360);
            }
            Texto(valor < 0 ? "–" : (temp ? valor + "°" : valor + "%"), fAnel, A(Color.White, ca), new RectangleF(cx - d / 2, cy - d / 2, d, d), sfC);
        }

        void DesenharSistema(RectangleF r, double ca)
        {
            float p = 16 * s;
            Texto(cfg.SecUso ? L.T("Sistema", "System") : L.T("Baterias", "Batteries"), fTit, A(Color.White, ca), Cabecalho(r, 200 * s), sfE);
            float y = r.Y + 42 * s;
            if (cfg.SecUso)
            {
                var nomes = new List<string> { "CPU", "RAM" }; var vals = new List<int> { sis.Cpu, sis.Ram }; var temps = new List<bool> { false, false };
                if (sis.TemUsoGpu) { nomes.Add("GPU"); vals.Add(sis.Gpu); temps.Add(false); }
                if (sis.TemTempGpu) { nomes.Add("GPU temp."); vals.Add(sis.GpuTemp); temps.Add(true); }
                float larg = r.Width - 2 * p - 10 * s, d = 48 * s;
                for (int i = 0; i < nomes.Count; i++)
                {
                    float cx = r.X + p + larg * (i + 0.5f) / nomes.Count;
                    Anel(cx, y + d / 2, d, vals[i], temps[i], ca);
                    Texto(nomes[i], fMini, A(CinzaEsc, ca), new RectangleF(cx - 45 * s, y + d + 3 * s, 90 * s, 17 * s), sfC);
                }
                y += 76 * s;
            }
            if (!cfg.SecBaterias) return;

            float yb = y, lim = r.Right - p - 10 * s;
            if (!sis.BateriasLidas || sis.Baterias.Count == 0)
            {
                string msg = sis.BateriasLidas && !sis.Lendo ? L.T("Nenhum fone, mouse ou controle com bateria encontrado", "No headphones, mouse or controller with a battery found") : L.T("Procurando dispositivos…", "Looking for devices…");
                Texto(msg, fMini, A(CinzaEsc, ca), new RectangleF(r.X + p, yb, lim - r.X - p, 22 * s), sfE);
                return;
            }
            for (int i = 0; i < Math.Min(4, sis.Baterias.Count); i++, yb += 26 * s)
            {
                var b = sis.Baterias[i];
                float cy = yb + 11 * s;
                Texto(b.Glifo, fIco, A(Color.White, ca), new RectangleF(r.X + p, yb, 20 * s, 22 * s), sfC);
                Texto(b.Nome, fSub, A(Color.White, ca), new RectangleF(r.X + p + 28 * s, yb, lim - r.X - p - 28 * s - 80 * s, 22 * s), sfE);
                Color cor = b.Pct <= 20 ? Vermelho : Color.White;
                var bat = new RectangleF(Px(lim - 26 * s), Px(cy - 5 * s), Px(23 * s), Px(10 * s));
                using (var pen = new Pen(A(Color.FromArgb(120, 255, 255, 255), ca), 1.2f * s))
                using (var pa = Pilula(bat, 3 * s, false)) g.DrawPath(pen, pa);
                using (var br = new SolidBrush(A(Color.FromArgb(120, 255, 255, 255), ca))) g.FillRectangle(br, bat.Right + 1 * s, cy - 2 * s, 1.6f * s, 4 * s);
                var cheio = new RectangleF(bat.X + 2 * s, bat.Y + 2 * s, Math.Max(1, (bat.Width - 4 * s) * b.Pct / 100f), bat.Height - 4 * s);
                using (var br = new SolidBrush(A(cor, ca))) using (var pa = Pilula(cheio, 1.5f * s, false)) g.FillPath(br, pa);
                Texto(b.Pct + "%", fSub, A(Cinza, ca), new RectangleF(lim - 80 * s, yb, 48 * s, 22 * s), sfD);
            }
        }

        // ---------- timer e cronômetro ----------

        float Aba(string t, bool sel, float x, float y, Action acao, double ca)
        {
            float w = Medir(t, fSub) + 22 * s, h = 24 * s;
            var rc = new RectangleF(Px(x), Px(y), Px(w), Px(h));
            int idx = btnR.Count; btnR.Add(rc); btnA.Add(acao);
            if (sel || hover == idx)
                using (var b = new SolidBrush(A(sel ? Color.FromArgb(44, 44, 48) : Color.FromArgb(24, 255, 255, 255), ca)))
                using (var pa = Pilula(rc, h / 2, false)) g.FillPath(b, pa);
            Texto(t, fSub, A(sel ? Color.White : Cinza, ca), rc, sfC);
            return rc.Right;
        }

        void BotaoRedondo(float cx, float cy, float raio, Color fundo, bool habilitado, Action acao, Action<Color> icone, double ca)
        {
            var rc = new RectangleF(cx - raio, cy - raio, raio * 2, raio * 2);
            using (var b = new SolidBrush(A(habilitado ? fundo : Color.FromArgb(30, 30, 33), ca))) g.FillEllipse(b, rc);
            Botao(rc, acao, habilitado, icone, ca);
        }

        // ---------- terminal ----------

        void FocarTerminal()
        {
            if (termFocado) return;
            var fg = N.GetForegroundWindow();
            if (fg != hwnd) termAntes = fg;
            N.SetForegroundWindow(hwnd);
            Activate();
            termFocado = true;
            Pedir();
        }

        // devolve o teclado para a janela de antes (Esc, ilha fechando)
        void SoltarTeclado()
        {
            if (!termFocado) return;
            termFocado = false;
            if (N.GetForegroundWindow() == hwnd && termAntes != IntPtr.Zero && N.IsWindow(termAntes)) N.SetForegroundWindow(termAntes);
            termAntes = IntPtr.Zero;
            Pedir();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (termFocado) { termFocado = false; termAntes = IntPtr.Zero; Pedir(); }   // clicou em outra janela
        }

        protected override bool IsInputKey(Keys k) { return termFocado || base.IsInputKey(k); }

        // ---- caixa de digitar: funciona como um campo de texto (cursor, seleção, copiar/recortar/colar) ----
        // a seleção vai de entAncora até termCursor; entAncora = -1 quando não há seleção
        bool EntSel { get { return entAncora >= 0 && entAncora != termCursor; } }

        void EntIntervalo(out int a, out int z) { a = Math.Min(entAncora, termCursor); z = Math.Max(entAncora, termCursor); }

        void ApagarEntSel()
        {
            if (!EntSel) { entAncora = -1; return; }
            int a, z; EntIntervalo(out a, out z);
            termEntrada = termEntrada.Remove(a, z - a); termCursor = a; entAncora = -1;
        }

        void InserirEntrada(string t)
        {
            ApagarEntSel();
            termEntrada = termEntrada.Insert(termCursor, t); termCursor += t.Length; termHist = -1;
        }

        // move o cursor; com Shift estende a seleção, sem Shift ela some
        void MoverCursor(int novo, bool shift)
        {
            if (shift) { if (entAncora < 0) entAncora = termCursor; }
            else entAncora = -1;
            termCursor = Math.Max(0, Math.Min(termEntrada.Length, novo));
        }

        void CopiarTexto(string t)
        {
            if (string.IsNullOrEmpty(t)) return;
            try { Clipboard.SetText(t); } catch { return; }
            termCopiadoAte = Agora + 1.3;
            var tm = new System.Windows.Forms.Timer { Interval = 1400 };
            tm.Tick += (a, b) => { tm.Stop(); tm.Dispose(); Pedir(); };
            tm.Start();
        }

        // o cursor pisca só enquanto a ilha está com o teclado; mexer nele deixa aceso de novo
        void AcenderCursor()
        {
            caretOn = true;
            if (tPisca == null)
            {
                tPisca = new System.Windows.Forms.Timer { Interval = 530 };
                tPisca.Tick += (a, b) =>
                {
                    if (!(termFocado && aberta && pagina == PTerm)) { tPisca.Stop(); caretOn = true; return; }
                    caretOn = !caretOn; Pedir();
                };
            }
            tPisca.Stop(); tPisca.Start();
        }

        int ColEntrada(float x)
        {
            int c = (int)Math.Round((x - termEntX) / monoW) + termEntDe;
            return Math.Max(0, Math.Min(termEntrada.Length, c));
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!termFocado || !aberta || pagina != PTerm) return;
            bool ctrl = e.Control, shift = e.Shift, feito = true;
            switch (e.KeyCode)
            {
                case Keys.Enter:
                    if (term.Rodando) break;
                    term.Executar(termEntrada);
                    termEntrada = ""; termCursor = 0; entAncora = -1; termHist = -1; termRolagem = 0;
                    break;
                case Keys.Escape:
                    if (TemSelecao) { LimparSelecao(); break; }   // primeiro Esc tira a seleção
                    if (EntSel) { entAncora = -1; break; }
                    SoltarTeclado(); Fechar(); break;
                case Keys.Back:
                    if (EntSel) ApagarEntSel();
                    else if (termCursor > 0)
                    {
                        int ini = ctrl ? InicioPalavra(termCursor) : termCursor - 1;
                        termEntrada = termEntrada.Remove(ini, termCursor - ini); termCursor = ini;
                    }
                    entAncora = -1;
                    break;
                case Keys.Delete:
                    if (EntSel) ApagarEntSel();
                    else if (termCursor < termEntrada.Length)
                    {
                        int fimD = ctrl ? FimPalavra(termCursor) : termCursor + 1;
                        termEntrada = termEntrada.Remove(termCursor, fimD - termCursor);
                    }
                    entAncora = -1;
                    break;
                case Keys.Left:
                    if (!shift && EntSel) { int a, z; EntIntervalo(out a, out z); MoverCursor(a, false); }
                    else MoverCursor(ctrl ? InicioPalavra(termCursor) : termCursor - 1, shift);
                    break;
                case Keys.Right:
                    if (!shift && EntSel) { int a, z; EntIntervalo(out a, out z); MoverCursor(z, false); }
                    else MoverCursor(ctrl ? FimPalavra(termCursor) : termCursor + 1, shift);
                    break;
                case Keys.Home: MoverCursor(0, shift); break;
                case Keys.End: MoverCursor(termEntrada.Length, shift); break;
                case Keys.Up:
                case Keys.Down:
                    var h = term.Historico;
                    if (h.Count == 0) break;
                    if (e.KeyCode == Keys.Up) termHist = termHist < 0 ? h.Count - 1 : Math.Max(0, termHist - 1);
                    else termHist = termHist < 0 ? -1 : termHist + 1;
                    if (termHist >= h.Count) termHist = -1;
                    termEntrada = termHist < 0 ? "" : h[termHist]; termCursor = termEntrada.Length; entAncora = -1;
                    break;
                case Keys.PageUp: termRolagem += 4; break;
                case Keys.PageDown: termRolagem = Math.Max(0, termRolagem - 4); break;
                case Keys.C:
                    if (!ctrl) { feito = false; break; }
                    if (TemSelecao) CopiarSelecao();   // seleção na saída
                    else if (EntSel) { int a, z; EntIntervalo(out a, out z); CopiarTexto(termEntrada.Substring(a, z - a)); }
                    else if (term.Rodando) term.Parar();
                    else { termEntrada = ""; termCursor = 0; entAncora = -1; }
                    break;
                case Keys.X:
                    if (!ctrl) { feito = false; break; }
                    if (EntSel) { int a, z; EntIntervalo(out a, out z); CopiarTexto(termEntrada.Substring(a, z - a)); ApagarEntSel(); }
                    break;
                case Keys.L: if (ctrl) { term.Limpar(); LimparSelecao(); } else feito = false; break;
                case Keys.A:
                    if (!ctrl) { feito = false; break; }
                    if (termEntrada.Length > 0) { LimparSelecao(); entAncora = 0; termCursor = termEntrada.Length; }   // texto digitado
                    else
                    {
                        int b0; var todas = term.Copia(out b0);   // caixa vazia: a saída toda
                        if (todas.Count > 0) { selA = b0; selAC = 0; selB = b0 + todas.Count - 1; selBC = todas[todas.Count - 1].Texto.Length; }
                    }
                    break;
                case Keys.V:
                    if (!ctrl) { feito = false; break; }
                    string cola = "";
                    try { cola = Clipboard.GetText(); } catch { }
                    cola = cola.Replace("\r\n", "; ").Replace("\n", "; ").Replace("\r", "").Replace("\t", " ");
                    InserirEntrada(cola);
                    break;
                case Keys.Tab: break;
                default: feito = false; break;
            }
            if (feito) { e.Handled = true; e.SuppressKeyPress = true; AcenderCursor(); Pedir(); }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (!termFocado || char.IsControl(e.KeyChar)) return;
            LimparSelecao();
            InserirEntrada(e.KeyChar.ToString());
            e.Handled = true;
            AcenderCursor();
            Pedir();
        }

        int InicioPalavra(int i)
        {
            while (i > 0 && termEntrada[i - 1] == ' ') i--;
            while (i > 0 && termEntrada[i - 1] != ' ') i--;
            return i;
        }

        int FimPalavra(int i)
        {
            while (i < termEntrada.Length && termEntrada[i] == ' ') i++;
            while (i < termEntrada.Length && termEntrada[i] != ' ') i++;
            return i;
        }

        static string PastaCurta(string p)
        {
            string casa = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (p.StartsWith(casa, StringComparison.OrdinalIgnoreCase)) p = "~" + p.Substring(casa.Length);
            return p;
        }

        // "Continuar no Terminal": a ilha não tem uma sessão aberta para entregar (cada comando roda
        // num PowerShell que já fechou), então a janela nova é montada para parecer a continuação:
        // abre na mesma pasta, mostra no topo o que estava na ilha (só texto, nada é rodado de novo) e
        // põe os comandos digitados na ilha no histórico do PowerShell, para a seta para cima achar.
        // Tudo vai num arquivo temporário que a própria janela nova lê e apaga.
        const string ScriptContinuar =
            "try {{ $f = '{0}'; $l = @(Get-Content -LiteralPath $f -Encoding UTF8); Remove-Item -LiteralPath $f -ErrorAction SilentlyContinue\n" +
            "foreach ($x in $l) {{ if ($x.Length -eq 0) {{ continue }}; $t = $x.Substring(1); switch ([string]$x[0]) {{\n" +
            "  '2' {{ Write-Host ('PS> ' + $t) -ForegroundColor DarkYellow }} '1' {{ Write-Host $t -ForegroundColor Red }} '0' {{ Write-Host $t }} }} }}\n" +
            "if ($l.Count) {{ Write-Host '{1}' -ForegroundColor DarkGray }}\n" +
            // o PSReadLine só lê o arquivo de histórico quando o prompt abre (depois deste script), então
            // basta acrescentar no fim do arquivo; o AddToHistory dele ainda não funciona a esta altura
            "$h = [string[]]@($l | Where-Object {{ $_.StartsWith('H') }} | ForEach-Object {{ $_.Substring(1) }})\n" +
            "if ($h.Count) {{ Import-Module PSReadLine -ErrorAction SilentlyContinue; $p = (Get-PSReadLineOption).HistorySavePath\n" +
            "  if ($p) {{ [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($p)); [IO.File]::AppendAllLines($p, $h) }} }} }} catch {{ }}";

        void AbrirTerminalDeVerdade()
        {
            string pasta = System.IO.Directory.Exists(term.Pasta) ? term.Pasta : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string arq = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "IlhaDinamica-terminal-" + DateTime.Now.Ticks + ".txt");
            try
            {
                var sb = new StringBuilder();
                int b0; var linhas = term.Copia(out b0);
                for (int i = 0; i < linhas.Count; i++)
                {
                    if (linhas[i].Continua) continue;
                    sb.Append((char)('0' + linhas[i].Tipo)).AppendLine(term.Texto(b0 + i, b0 + i + LinhasQuebradas(linhas, i)));
                }
                foreach (var c in term.TirarParaHistorico()) sb.Append('H').AppendLine(c);
                System.IO.File.WriteAllText(arq, sb.ToString(), new UTF8Encoding(true));
            }
            catch { arq = null; }
            string ps = "-NoExit -NoLogo" + (arq == null ? "" : " -EncodedCommand " +
                Convert.ToBase64String(Encoding.Unicode.GetBytes(string.Format(ScriptContinuar, arq.Replace("'", "''"), L.T("--- continuando da Ilha Dinâmica ---", "--- continued from Ilha Dinâmica ---")))));
            Fechar();
            try { Process.Start(new ProcessStartInfo("wt.exe", "-d \"" + pasta.TrimEnd('\\') + "\\.\" powershell.exe " + ps) { UseShellExecute = true }); }
            catch
            {
                try { Process.Start(new ProcessStartInfo("powershell.exe", ps) { UseShellExecute = true, WorkingDirectory = pasta }); } catch { }
            }
        }

        static int LinhasQuebradas(List<Terminal.Linha> l, int i)
        {
            int n = 0;
            while (i + n + 1 < l.Count && l[i + n + 1].Continua) n++;
            return n;
        }

        // PowerShell numa caixinha: cabeçalho com a pasta, as últimas linhas da saída e a linha de digitar
        void DesenharTerminal(RectangleF r, double ca)
        {
            float p = 16 * s, dir = r.Right - 26 * s;
            // cabeçalho: mesmo lugar e tamanho do título das outras seções
            var cab = Cabecalho(r, 120 * s);
            Texto("PowerShell", fTit, A(Color.White, ca), cab, sfE);
            float px = r.X + p + Medir("PowerShell", fTit) + 8 * s;
            float rb = 12 * s, cxAbrir = dir - rb, cy = cab.Y + cab.Height / 2;
            Botao(new RectangleF(cxAbrir - rb, cy - rb, rb * 2, rb * 2), AbrirTerminalDeVerdade, true,
                c => Texto("\uE8A7", fIco, A(Cinza, ca), new RectangleF(cxAbrir - rb, cy - rb, rb * 2, rb * 2), sfC), ca);
            float limCab = cxAbrir - rb - 6 * s;
            if (term.Rodando)
            {
                float cxPara = cxAbrir - rb * 2 - 4 * s;
                Botao(new RectangleF(cxPara - rb, cy - rb, rb * 2, rb * 2), () => term.Parar(), true,
                    c => { using (var b = new SolidBrush(A(Laranja, ca))) g.FillRectangle(b, cxPara - 4.5f * s, cy - 4.5f * s, 9 * s, 9 * s); }, ca);
                limCab = cxPara - rb - 6 * s;
            }
            var linhaCab = new RectangleF(px, cab.Y + 1 * s, limCab - px, cab.Height);   // fonte menor: um tico para baixo, na mesma linha de base
            if (Agora < termCopiadoAte) Texto(L.T("copiado", "copied"), fMini, A(Verde, ca), linhaCab, sfE);
            else Texto(PastaCurta(term.Pasta), fMini, A(CinzaEsc, ca), linhaCab, sfE);

            // saída
            // caixa de digitar em pílula, como a própria ilha, com a margem de 16 embaixo
            float caixaH = 32 * s, caixaY = r.Bottom - p - caixaH;
            float topo = r.Y + 44 * s, lh = 14.5f * s;
            int cabem = Math.Max(1, (int)((caixaY - 6 * s - topo) / lh));
            int baseL; var linhas = term.Copia(out baseL);
            termRolagem = Math.Max(0, Math.Min(termRolagem, linhas.Count - cabem));
            int fim = linhas.Count - termRolagem, ini = Math.Max(0, fim - cabem);
            float x0 = r.X + p;
            int vazias = cabem - (fim - ini);
            termTopoY = topo + vazias * lh; termLh = lh; termPrimeira = baseL + ini; termVisiveis = fim - ini; termX0 = x0;
            termSaidaR = new RectangleF(x0, topo, dir - x0, cabem * lh);
            termVis = linhas.GetRange(ini, fim - ini);
            if (TemSelecao)
            {
                int l0, c0, l1, c1; OrdemSel(out l0, out c0, out l1, out c1);
                using (var b = new SolidBrush(A(Color.FromArgb(90, 255, 159, 10), ca)))
                    for (int i = Math.Max(ini, l0 - baseL); i < fim && i <= l1 - baseL; i++)
                    {
                        var tl = linhas[i];
                        int a = i + baseL == l0 ? Math.Min(c0, tl.Texto.Length) : 0;
                        int z = i + baseL == l1 ? Math.Min(c1, tl.Texto.Length) : tl.Texto.Length;
                        float sx = x0 + (tl.Tipo == 2 ? monoW * 2 : 0);
                        float w = (z - a) * monoW + (i + baseL < l1 ? monoW * 0.6f : 0);   // linha que continua: um tiquinho a mais, como no terminal
                        if (w > 0) g.FillRectangle(b, sx + a * monoW, termTopoY + (i - ini) * lh, w, lh);
                    }
            }
            if (linhas.Count == 0)
            {
                Texto(L.T("rode qualquer comando do PowerShell aqui", "run any PowerShell command here"), fMini, A(CinzaEsc, ca), new RectangleF(x0, topo + 4 * s, dir - x0, 18 * s), sfE);
                Texto(L.T("Enter roda  ·  ↑ ↓ histórico  ·  arraste e Ctrl+C copia  ·  Esc fecha", "Enter runs  ·  ↑ ↓ history  ·  drag and Ctrl+C copies  ·  Esc closes"), fMini, A(Color.FromArgb(90, 90, 96), ca), new RectangleF(x0, topo + 24 * s, dir - x0, 18 * s), sfE);
            }
            for (int i = ini; i < fim; i++)
            {
                var l = linhas[i];
                float y = topo + (i - ini + (cabem - (fim - ini))) * lh;
                var rc = new RectangleF(x0, y, dir - x0, lh);
                if (l.Tipo == 2)
                {
                    Texto("›", fMono, A(Laranja, ca), rc, sfMono);
                    Texto(l.Texto, fMono, A(Color.White, ca), new RectangleF(x0 + monoW * 2, y, dir - x0 - monoW * 2, lh), sfMono);
                }
                else Texto(l.Texto, fMono, A(l.Tipo == 1 ? Color.FromArgb(255, 110, 100) : Color.FromArgb(205, 205, 210), ca), rc, sfMono);
            }
            if (termRolagem > 0)
                Texto("↓ " + termRolagem, fMini, A(CinzaEsc, ca), new RectangleF(dir - 60 * s, topo - 2 * s, 60 * s, 16 * s), sfD);

            // linha de digitar
            var caixa = new RectangleF(Px(x0), Px(caixaY), Px(dir - x0), Px(caixaH));
            termCaixaR = caixa;
            using (var b = new SolidBrush(A(Color.FromArgb(26, 26, 29), ca)))
            using (var pa = Pilula(caixa, caixa.Height / 2, false)) g.FillPath(b, pa);
            if (termFocado)
                using (var pen = new Pen(A(Color.FromArgb(110, 255, 159, 10), ca), 1f * s))
                using (var pa = Pilula(caixa, caixa.Height / 2, false)) g.DrawPath(pen, pa);
            float tx = caixa.X + 14 * s;
            Texto("›", fMono, A(term.Rodando ? CinzaEsc : Laranja, ca), new RectangleF(tx, caixa.Y, 12 * s, caixa.Height), sfMono);
            tx += monoW * 2;
            float larg = caixa.Right - 14 * s - tx;
            if (term.Rodando)
                Texto(L.T("rodando…  Ctrl+C para parar", "running…  Ctrl+C to stop"), fMini, A(CinzaEsc, ca), new RectangleF(tx, caixa.Y, larg, caixa.Height), sfE);
            else if (termEntrada.Length == 0 && !termFocado)
                Texto(L.T("clique para digitar", "click to type"), fMini, A(CinzaEsc, ca), new RectangleF(tx, caixa.Y, larg, caixa.Height), sfE);
            else
            {
                // janela do texto que aparece: só anda quando o cursor sai dela
                int vis = Math.Max(5, (int)(larg / monoW) - 1);
                if (termCursor < termEntDe) termEntDe = termCursor;
                if (termCursor > termEntDe + vis) termEntDe = termCursor - vis;
                termEntDe = Math.Max(0, Math.Min(termEntDe, Math.Max(0, termEntrada.Length - vis)));
                int de = termEntDe;
                termEntX = tx;
                if (EntSel)
                {
                    int a, z; EntIntervalo(out a, out z);
                    a = Math.Max(a, de); z = Math.Min(z, de + vis);
                    if (z > a)
                        using (var b = new SolidBrush(A(Color.FromArgb(110, 255, 159, 10), ca)))
                            g.FillRectangle(b, tx + (a - de) * monoW, caixa.Y + 5 * s, (z - a) * monoW, caixa.Height - 10 * s);
                }
                string parte = termEntrada.Substring(de, Math.Min(vis, termEntrada.Length - de));
                Texto(parte, fMono, A(Color.White, ca), new RectangleF(tx, caixa.Y, larg, caixa.Height), sfMono);
                if (termFocado && caretOn)
                    using (var b = new SolidBrush(A(Laranja, ca)))
                        g.FillRectangle(b, Px(tx + (termCursor - de) * monoW), caixa.Y + 7 * s, Math.Max(1, 1.5f * s), caixa.Height - 14 * s);
            }
        }

        void DesenharTimer(RectangleF r, double ca)
        {
            float p = 16 * s;
            // abas na linha do cabeçalho, a partir da margem de 16 (longe da curva do canto na ilha flutuante)
            float x = Aba("Timer", crono.ModoTimer, r.X + p, r.Y + 13 * s, () => { crono.ModoTimer = true; AtualizarAlvo(); }, ca);
            Aba(L.T("Cronômetro", "Stopwatch"), !crono.ModoTimer, x + 2 * s, r.Y + 13 * s, () => { crono.ModoTimer = false; AtualizarAlvo(); }, ca);

            bool timer = crono.ModoTimer;
            bool andando = timer ? crono.TimerAndando : crono.CronoAndando;
            bool usado = timer ? crono.TimerUsado : crono.CronoUsado;
            string txt;
            if (timer) txt = TempoTimer(crono.Restante);
            else { var d = crono.Decorrido; txt = Tempo(d) + "," + (d.Milliseconds / 100); }
            Color cor = andando ? Laranja : (usado ? Color.White : CinzaEsc);
            // tempo e botões redondos no meio do espaço entre o cabeçalho e o fundo (ou os botões de somar)
            float cy = r.Y + 67 * s, rb = 21 * s;
            Texto(txt, fRel, A(cor, ca), new RectangleF(r.X + p - 2 * s, cy - 24 * s, 220 * s, 48 * s), sfE);

            // play/pausa (laranja) e zerar (cinza), como no relógio do iPhone
            float cxPlay = r.Right - 26 * s - rb, cxZerar = cxPlay - rb * 2 - 12 * s;
            BotaoRedondo(cxZerar, cy, rb, Color.FromArgb(44, 44, 48), usado || andando,
                () => { if (timer) crono.TimerZerar(); else crono.CronoZerar(); AtualizarAlvo(); },
                c => Texto(timer ? GFechar : GZerar, fIco, c, new RectangleF(cxZerar - rb, cy - rb, rb * 2, rb * 2), sfC), ca);
            bool podePlay = !timer || crono.TimerUsado;
            BotaoRedondo(cxPlay, cy, rb, Color.FromArgb(70, 255, 159, 10), podePlay,
                () => { if (timer) crono.TimerPlayPausa(); else crono.CronoPlayPausa(); AtualizarAlvo(); },
                c =>
                {
                    var ci = podePlay ? A(Laranja, ca) : c;
                    if (andando) Pausa(cxPlay, cy, 15 * s, ci); else Play(cxPlay + 1 * s, cy, 15 * s, ci);
                }, ca);

            if (!timer) return;
            // somar tempo ao timer (funciona também com ele andando)
            string[] rot = { "+30 s", "+1 min", "+5 min", "+15 min" };
            double[] seg = { 30, 60, 300, 900 };
            float h = 26 * s, y = r.Bottom - p - h, gap = 8 * s, larg = r.Right - 26 * s - (r.X + p), w = (larg - gap * 3) / 4;
            for (int i = 0; i < 4; i++)
            {
                var rc = new RectangleF(Px(r.X + p + i * (w + gap)), Px(y), Px(w), Px(h));
                double sx = seg[i];
                int idx = btnR.Count; btnR.Add(rc); btnA.Add(() => { crono.Somar(TimeSpan.FromSeconds(sx)); AtualizarAlvo(); });
                using (var b = new SolidBrush(A(hover == idx ? Color.FromArgb(48, 48, 52) : Color.FromArgb(30, 30, 33), ca)))
                using (var pa = Pilula(rc, h / 2, false)) g.FillPath(b, pa);
                Texto(rot[i], fMini, A(Color.White, ca), rc, sfC);
            }
        }

        void AbertaMidia(RectangleF r, double ca)
        {
            float p = 16 * s, lado = 60 * s;
            Capa(r.X + p, r.Y + p, lado, 18 * s, ca);   // raio concêntrico com a ilha (34 - 16)
            float tx = r.X + p + lado + 14 * s, tw = r.Right - p - tx - 32 * s;
            Texto(midia.Titulo, fTit, A(Color.White, ca), new RectangleF(tx, r.Y + p + 1 * s, tw, 21 * s), sfE);
            Texto(midia.Artista, fSub, A(Cinza, ca), new RectangleF(tx, r.Y + p + 21 * s, tw, 19 * s), sfE);
            if (!PilulaApp(tx, r.Y + p + 48.5f * s, tw, ca))
                Texto(midia.App, fMini, A(CinzaEsc, ca), new RectangleF(tx, r.Y + p + 40 * s, tw, 17 * s), sfE);
            Equalizador(r.Right - p - 10 * s, r.Y + p + 11 * s, 15 * s, ca);
            Pontinhos(r.Right - p - 28 * s, r.Y + p + 11 * s, ca);

            BarraTempo(r.X + p, r.Width - 2 * p - 10 * s, r.Y + p + lado + 15 * s, ca);
            Controles(Px(r.X + r.Width / 2 - 5 * s), Px(r.Bottom - p - 15 * s), 64 * s, 20 * s, 21 * s, 16 * s, 20 * s, ca);
        }

        // player com a capa de fundo: a capa cobre a ilha inteira, escurecida para o texto e os botões aparecerem;
        // o resto fica no mesmo lugar do player inteiro, só que sem a capa pequena
        void AbertaMidiaFundo(RectangleF r, double ca)
        {
            double aw, ah; TamanhoAberta(out aw, out ah);
            int W = (int)Math.Round(aw * s), H = (int)Math.Round(ah * s);
            if (!ReferenceEquals(capaFonte, midia.Capa)) { LimparCapas(); capaFonte = midia.Capa; }
            if (capaFundo == null || capaFundo.Width != W || capaFundo.Height != H)
            {
                if (capaFundo != null) capaFundo.Dispose();
                capaFundo = FundoDaCapa(midia.Capa, midia.CapaOriginal, W, H);
            }
            // tamanho fixo, preso no topo e no meio: enquanto a ilha abre, a capa vai sendo revelada, sem esticar
            var dst = new Rectangle((int)Math.Round(r.X + r.Width / 2 - W / 2f), (int)Math.Round(r.Y), W, H);
            var iq = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            using (var ia = new ImageAttributes())
            {
                ia.SetColorMatrix(new ColorMatrix { Matrix33 = (float)Math.Min(1, ca * 1.4) });
                g.DrawImage(capaFundo, dst, 0, 0, W, H, GraphicsUnit.Pixel, ia);
            }
            g.InterpolationMode = iq;

            float p = 18 * s, tw = r.Width - 2 * p - 34 * s;
            Texto(midia.Titulo, fTit, A(Color.White, ca), new RectangleF(r.X + p, r.Y + p, tw, 21 * s), sfE);
            Texto(midia.Artista, fSub, A(Color.FromArgb(215, 215, 220), ca), new RectangleF(r.X + p, r.Y + p + 20 * s, tw, 19 * s), sfE);
            if (!PilulaApp(r.X + p, r.Y + p + 47.5f * s, tw, ca))
                Texto(midia.App, fMini, A(Color.FromArgb(160, 160, 168), ca), new RectangleF(r.X + p, r.Y + p + 39 * s, tw, 17 * s), sfE);
            Equalizador(r.Right - 16 * s - 10 * s, r.Y + 16 * s + 11 * s, 15 * s, ca);
            Pontinhos(r.Right - 16 * s - 28 * s, r.Y + 16 * s + 11 * s, ca);
            float pb = 16 * s;
            BarraTempo(r.X + pb, r.Width - 2 * pb - 10 * s, r.Y + pb + 60 * s + 15 * s, ca);
            Controles(Px(r.X + r.Width / 2 - 5 * s), Px(r.Bottom - pb - 15 * s), 64 * s, 20 * s, 21 * s, 16 * s, 20 * s, ca);
        }

        // recorta o meio da capa no formato da ilha e escurece: mais em cima (título) e embaixo (botões)
        // A capa guardada é um quadrado de 160 px; esticada até a largura da ilha ela fica borrada. Então o
        // fundo sai do arquivo original (aberto só agora e solto logo em seguida; fica só o fundo pronto).
        static Bitmap FundoDaCapa(Bitmap pequena, byte[] original, int W, int H)
        {
            Image grande = null;
            if (original != null) try { grande = Image.FromStream(new System.IO.MemoryStream(original)); } catch { }
            try { return FundoDaCapa(grande ?? pequena, W, H); }
            finally { if (grande != null) grande.Dispose(); }
        }

        static Bitmap FundoDaCapa(Image capa, int W, int H)
        {
            var bmp = new Bitmap(W, H, PixelFormat.Format32bppPArgb);
            using (var gg = Graphics.FromImage(bmp))
            {
                gg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                gg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float esc = Math.Max((float)W / capa.Width, (float)H / capa.Height);
                float sw = W / esc, sh = H / esc;
                using (var ia = new ImageAttributes())
                {
                    ia.SetWrapMode(WrapMode.TileFlipXY);
                    gg.DrawImage(capa, new Rectangle(0, 0, W, H), (capa.Width - sw) / 2, (capa.Height - sh) * 0.4f, sw, sh, GraphicsUnit.Pixel, ia);
                }
                // capa pequena esticada (o Chrome manda a do YouTube com 150x83): realce para devolver as bordas
                if (esc > 1.3f) Realcar(bmp, 0.9f);
                using (var lg = new LinearGradientBrush(new Rectangle(0, 0, W, H), Color.Black, Color.Black, 90f))
                {
                    lg.InterpolationColors = new ColorBlend
                    {
                        Colors = new[] { Color.FromArgb(150, 0, 0, 0), Color.FromArgb(95, 0, 0, 0), Color.FromArgb(130, 0, 0, 0), Color.FromArgb(215, 0, 0, 0) },
                        Positions = new[] { 0f, 0.38f, 0.6f, 1f }
                    };
                    gg.FillRectangle(lg, 0, 0, W, H);
                }
            }
            return bmp;
        }

        // "Máscara de nitidez": imagem + força × (imagem − versão borrada). O borrão é uma caixa de 5 px
        // passada duas vezes em cada direção (quase um gaussiano). Roda uma vez por capa.
        static void Realcar(Bitmap bmp, float forca)
        {
            int W = bmp.Width, H = bmp.Height;
            var bd = bmp.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
            var px = new byte[W * H * 4];
            for (int y = 0; y < H; y++) System.Runtime.InteropServices.Marshal.Copy(bd.Scan0 + y * bd.Stride, px, y * W * 4, W * 4);
            var bl = new float[px.Length]; var tmp = new float[px.Length];
            for (int i = 0; i < px.Length; i++) bl[i] = px[i];
            for (int passe = 0; passe < 2; passe++)
            {
                Caixa(bl, tmp, W, H, 4); Caixa(tmp, bl, W, H, W * 4);
            }
            for (int i = 0; i < px.Length; i++)
            {
                if ((i & 3) == 3) continue;   // alfa fica
                float v = px[i] + forca * (px[i] - bl[i]);
                px[i] = (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
            }
            for (int y = 0; y < H; y++) System.Runtime.InteropServices.Marshal.Copy(px, y * W * 4, bd.Scan0 + y * bd.Stride, W * 4);
            bmp.UnlockBits(bd);
        }

        // média de 5 vizinhos numa direção (passo 4 = na linha, W*4 = na coluna)
        static void Caixa(float[] de, float[] para, int W, int H, int passo)
        {
            int linhas = passo == 4 ? H : W, tam = passo == 4 ? W : H;
            for (int l = 0; l < linhas; l++)
                for (int c = 0; c < 3; c++)
                {
                    int ini = (passo == 4 ? l * W * 4 : l * 4) + c;
                    for (int k = 0; k < tam; k++)
                    {
                        float soma = 0;
                        for (int d = -2; d <= 2; d++) { int j = Math.Max(0, Math.Min(tam - 1, k + d)); soma += de[ini + j * passo]; }
                        para[ini + k * passo] = soma / 5;
                    }
                }
        }

        // player pela metade: capa maior e nome do lado, barra e botões menores embaixo; à direita, o calendário do mês
        void AbertaMidiaDividida(RectangleF r, double ca)
        {
            float p = 16 * s, lado = 64 * s, meio = Px(r.X + r.Width / 2);
            Capa(r.X + p, r.Y + p, lado, 18 * s, ca);
            float tx = r.X + p + lado + 11 * s, tw = meio - 4 * s - tx;
            Texto(midia.Titulo, fTit, A(Color.White, ca), new RectangleF(tx, r.Y + p + 3 * s, tw, 21 * s), sfE);
            Texto(midia.Artista, fSub, A(Cinza, ca), new RectangleF(tx, r.Y + p + 23 * s, tw, 19 * s), sfE);
            float ey = r.Y + p + lado - 10 * s;
            if (!PilulaApp(tx, ey, meio - 14 * s - tx, ca)) Equalizador(tx + 6 * s, ey, 13 * s, ca);   // a pílula de troca toma o lugar do equalizador
            Pontinhos(meio - 6 * s, ey, ca);

            float esq = r.X + p, larg = meio - 6 * s - esq;
            barraHit = RectangleF.Empty;
            if (midia.TemTempo) BarraTempo(esq, larg, r.Y + p + lado + 14 * s, ca);
            Controles(Px(esq + larg / 2), Px(r.Bottom - p - 13 * s), 35 * s, 15 * s, 18 * s, 12 * s, 15 * s, ca);

            using (var pen = new Pen(A(Color.FromArgb(28, 255, 255, 255), ca), Math.Max(1, s)))
                g.DrawLine(pen, meio + 8 * s, r.Y + p + 2 * s, meio + 8 * s, r.Bottom - p - 2 * s);
            Calendario(new RectangleF(meio + 20 * s, r.Y + p - 2 * s, r.Right - p - 16 * s - (meio + 20 * s), r.Height - 2 * p + 4 * s), ca);
        }

        // Mais de um app com mídia (ex.: Spotify e o YouTube no Chrome): no lugar do nome do app, uma pílula
        // com o nome e ⇄; o clique passa para o próximo app, e a ilha fica nele. cy = centro da linha.
        bool PilulaApp(float x, float cy, float largMax, double ca)
        {
            if (midia.Quantas < 2) return false;
            float h = 18 * s, ico = 13 * s, larg = Math.Min(largMax, Medir(midia.App, fMini) + ico + 20 * s);
            if (larg < ico + 24 * s) return false;
            var rc = new RectangleF(Px(x), Px(cy - h / 2), Px(larg), Px(h));
            int idx = btnR.Count; btnR.Add(rc); btnA.Add(() => midia.TrocarApp());
            using (var b = new SolidBrush(A(hover == idx ? Color.FromArgb(64, 64, 70) : Color.FromArgb(44, 44, 48), ca)))
            using (var pa = Pilula(rc, h / 2, false)) g.FillPath(b, pa);
            Texto(midia.App, fMini, A(Color.FromArgb(225, 225, 230), ca), new RectangleF(rc.X + 8 * s, rc.Y, rc.Width - ico - 14 * s, h), sfE);
            Texto("\uE8AB", fIcoP, A(Cinza, ca), new RectangleF(rc.Right - ico - 6 * s, rc.Y, ico, h), sfC);   // ⇄
            return true;
        }

        // barra de tempo da música (clique ou arraste para ir a outro ponto), com os tempos embaixo
        void BarraTempo(float x, float largura, float y, double ca)
        {
            barraHit = RectangleF.Empty;
            if (!midia.TemTempo) return;
            var dur = midia.Duracao; var pos = midia.PosicaoAgora();
            float fr = dur.TotalSeconds > 0 ? (float)(pos.TotalSeconds / dur.TotalSeconds) : 0;
            if (arrastandoBarra) { fr = barraFr; pos = TimeSpan.FromSeconds(dur.TotalSeconds * fr); }
            // a barra engrossa com o mouse em cima
            bool grossa = midia.PodeBuscar && (sobreBarra || arrastandoBarra);
            float alt = Px((grossa ? 7 : 4) * s), cyb = y + 2 * s;
            var barra = new RectangleF(Px(x), Px(cyb - alt / 2), Px(largura), alt);
            barraR = barra;
            if (midia.PodeBuscar) barraHit = new RectangleF(barra.X - 4 * s, cyb - 9 * s, barra.Width + 8 * s, 18 * s);
            using (var b = new SolidBrush(A(Color.FromArgb(50, 255, 255, 255), ca)))
            using (var pa = Pilula(barra, alt / 2, false)) g.FillPath(b, pa);
            if (fr > 0)
                using (var b = new SolidBrush(A(Color.FromArgb(235, 255, 255, 255), ca)))
                using (var pa = Pilula(new RectangleF(barra.X, barra.Y, Math.Max(alt, barra.Width * fr), barra.Height), alt / 2, false)) g.FillPath(b, pa);
            Color ct = grossa ? Cinza : CinzaEsc;
            Texto(Tempo(pos), fMini, A(ct, ca), new RectangleF(barra.X, y + 7 * s, 80 * s, 17 * s), sfE);
            Texto("-" + Tempo(dur - pos), fMini, A(ct, ca), new RectangleF(barra.Right - 80 * s, y + 7 * s, 80 * s, 17 * s), sfD);
        }

        // voltar N s, anterior, play/pausa, próxima, avançar N s; passo = distância entre os botões
        void Controles(float cx, float cy, float passo, float br, float tPulo, float tAnt, float tPlay, double ca)
        {
            if (midia.TemTempo && midia.PodeBuscar)
            {
                int sv = cfg.PularVolta, sf = cfg.PularFrente;
                float d = passo * 2;
                Botao(new RectangleF(cx - d - br, cy - br, br * 2, br * 2), () => midia.Pular(-sv), true,
                    c => IconePulo(cx - d, cy, tPulo, c, sv, true), ca);
                Botao(new RectangleF(cx + d - br, cy - br, br * 2, br * 2), () => midia.Pular(sf), true,
                    c => IconePulo(cx + d, cy, tPulo, c, sf, false), ca);
            }
            Botao(new RectangleF(cx - passo - br, cy - br, br * 2, br * 2), midia.Anterior, midia.PodeAnt, c => Pular(cx - passo, cy, tAnt, c, true), ca);
            Botao(new RectangleF(cx - br, cy - br, br * 2, br * 2), midia.PlayPause, true, c => { if (midia.Tocando) Pausa(cx, cy, tPlay, c); else Play(cx, cy, tPlay, c); }, ca);
            Botao(new RectangleF(cx + passo - br, cy - br, br * 2, br * 2), midia.Proxima, midia.PodeProx, c => Pular(cx + passo, cy, tAnt, c, false), ca);
        }

        // calendário do mês, com o dia de hoje marcado. Só desenho: nada fica guardado nem é lido de fora.
        void Calendario(RectangleF a, double ca)
        {
            var hoje = DateTime.Today;
            var cult = CultureInfo.GetCultureInfo(L.Pt ? "pt-BR" : "en-US");
            string mes = hoje.ToString(L.Pt ? "MMMM 'de' yyyy" : "MMMM yyyy", cult);
            mes = char.ToUpper(mes[0]) + mes.Substring(1);
            Texto(mes, fAnel, A(Color.White, ca), new RectangleF(a.X, a.Y, a.Width, 18 * s), sfE);
            string[] dias = L.Pt ? new[] { "D", "S", "T", "Q", "Q", "S", "S" } : new[] { "S", "M", "T", "W", "T", "F", "S" };
            float cw = a.Width / 7, y = a.Y + 23 * s;
            for (int i = 0; i < 7; i++)
                Texto(dias[i], fCard, A(CinzaEsc, ca), new RectangleF(a.X + i * cw, y, cw, 14 * s), sfC);
            y += 16 * s;
            int col = (int)new DateTime(hoje.Year, hoje.Month, 1).DayOfWeek, n = DateTime.DaysInMonth(hoje.Year, hoje.Month);
            int linhas = (col + n + 6) / 7;
            float lh = Math.Min(17 * s, (a.Bottom - y) / linhas);
            for (int d = 1; d <= n; d++)
            {
                int k = col + d - 1;
                var cel = new RectangleF(a.X + (k % 7) * cw, y + (k / 7) * lh, cw, lh);
                Color c = d < hoje.Day ? CinzaEsc : Cinza;
                if (d == hoje.Day)
                {
                    float rr = Math.Min(cw, lh) / 2 + 0.5f * s;
                    using (var b = new SolidBrush(A(Color.White, ca)))
                        g.FillEllipse(b, cel.X + cel.Width / 2 - rr, cel.Y + cel.Height / 2 - rr, rr * 2, rr * 2);
                    c = Color.Black;
                }
                Texto(d.ToString(CultureInfo.InvariantCulture), fCard, A(c, ca), cel, sfC);
            }
        }

        void AbertaRelogio(RectangleF r, double ca)
        {
            float p = 20 * s;
            var agora = DateTime.Now;
            Texto(agora.ToString("HH:mm"), fRel, A(Color.White, ca), new RectangleF(r.X + p - 2 * s, r.Y + 10 * s, 200 * s, 48 * s), sfE);
            // a data segue o idioma da ilha (português ou inglês), não o formato regional
            string data = L.Pt ? agora.ToString("dddd, d 'de' MMMM", CultureInfo.GetCultureInfo("pt-BR"))
                               : agora.ToString("dddd, MMMM d", CultureInfo.GetCultureInfo("en-US"));
            if (data.Length > 0) data = char.ToUpper(data[0]) + data.Substring(1);
            Texto(data, fSub, A(Cinza, ca), new RectangleF(r.X + p, r.Y + 57 * s, r.Width - 2 * p, 19 * s), sfE);

            float y = r.Y + 88 * s;
            if (priv.Mic.Count > 0) { Linha(r, y, Laranja, L.T("Microfone em uso", "Microphone in use"), string.Join(", ", priv.Mic), null, ca); y += 26 * s; }
            if (priv.Cam.Count > 0) { Linha(r, y, Verde, L.T("Câmera em uso", "Camera in use"), string.Join(", ", priv.Cam), null, ca); y += 26 * s; }
            if (notif > 0)
            {
                string t = notif == 1 ? L.T("1 notificação nova", "1 new notification") : notif + L.T(" notificações novas", " new notifications");
                Linha(r, y, Color.White, t, L.T("abrir", "open"), () => { notif = 0; try { Process.Start("ms-actioncenter:"); } catch { } Fechar(); }, ca);
            }
        }

        void Linha(RectangleF r, float y, Color ponto, string t1, string t2, Action acao, double ca)
        {
            float p = 20 * s, rad = 3.5f * s, cy = y + 11 * s;
            if (acao != null)
            {
                var hit = new RectangleF(r.X + 10 * s, y, r.Width - 20 * s, 22 * s);
                int idx = btnR.Count; btnR.Add(hit); btnA.Add(acao);
                if (hover == idx) using (var b = new SolidBrush(A(Color.FromArgb(24, 255, 255, 255), ca))) using (var pa = Pilula(hit, 11 * s, false)) g.FillPath(b, pa);
            }
            using (var b = new SolidBrush(A(ponto, ca))) g.FillEllipse(b, r.X + p, cy - rad, rad * 2, rad * 2);
            float tx = r.X + p + 15 * s;
            float w1 = Medir(t1, fSub);
            Texto(t1, fSub, A(Color.White, ca), new RectangleF(tx, y, w1 + 8 * s, 22 * s), sfE);
            if (acao != null) Texto(t2 + " ›", fSub, A(Cinza, ca), new RectangleF(r.X, y, r.Width - p, 22 * s), sfD);
            else Texto("· " + t2, fSub, A(Cinza, ca), new RectangleF(tx + w1 + 7 * s, y, r.Right - p - (tx + w1 + 7 * s), 22 * s), sfE);
        }

        static string Tempo(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            return t.TotalHours >= 1 ? string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds)
                                     : string.Format("{0}:{1:00}", (int)t.TotalMinutes, t.Seconds);
        }

        // ícones de controle desenhados em vetor (triângulos com cantos levemente arredondados)
        void Triangulo(Brush b, PointF a, PointF c, PointF d)
        {
            using (var p = new GraphicsPath())
            using (var pen = new Pen(b, 1.6f * s) { LineJoin = LineJoin.Round })
            {
                p.AddPolygon(new[] { a, c, d });
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }
        }

        void Play(float cx, float cy, float t, Color c)
        {
            using (var b = new SolidBrush(c))
            {
                float h = t * 0.95f, w = t * 0.82f, x = cx - w * 0.38f;
                Triangulo(b, new PointF(x, cy - h / 2), new PointF(x + w, cy), new PointF(x, cy + h / 2));
            }
        }

        void Pausa(float cx, float cy, float t, Color c)
        {
            float w = t * 0.27f, gap = t * 0.24f;
            using (var b = new SolidBrush(c))
            {
                using (var p = Pilula(new RectangleF(cx - gap / 2 - w, cy - t / 2, w, t), w * 0.3f, false)) g.FillPath(b, p);
                using (var p = Pilula(new RectangleF(cx + gap / 2, cy - t / 2, w, t), w * 0.3f, false)) g.FillPath(b, p);
            }
        }

        // seta em arco com o número de segundos embaixo (↺ 10 / 30 ↻). Desenhada aqui e não com os
        // ícones da fonte, que só têm "10" para trás e "30" para frente.
        void IconePulo(float cx, float cy, float t, Color c, int seg, bool tras)
        {
            float R = t * 0.46f, oy = cy - t * 0.02f;
            using (var pen = new Pen(c, Math.Max(1.2f, t * 0.085f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(pen, cx - R, oy - R, 2 * R, 2 * R, 195, 150);
            double ang = (tras ? 195 : 345) * Math.PI / 180;
            float ex = cx + R * (float)Math.Cos(ang), ey = oy + R * (float)Math.Sin(ang);
            float dx = tras ? (float)Math.Sin(ang) : -(float)Math.Sin(ang), dy = tras ? -(float)Math.Cos(ang) : (float)Math.Cos(ang);
            float a = t * 0.27f, nx = -dy, ny = dx;
            using (var b = new SolidBrush(c))
                Triangulo(b, new PointF(ex + dx * a * 0.6f, ey + dy * a * 0.6f),
                    new PointF(ex - dx * a * 0.25f + nx * a * 0.5f, ey - dy * a * 0.25f + ny * a * 0.5f),
                    new PointF(ex - dx * a * 0.25f - nx * a * 0.5f, ey - dy * a * 0.25f - ny * a * 0.5f));
            Texto(seg.ToString(CultureInfo.InvariantCulture), fPulo, c, new RectangleF(cx - t, oy - t * 0.2f, 2 * t, t * 0.62f), sfC);
        }

        // dois triângulos (⏮ / ⏭)
        void Pular(float cx, float cy, float t, Color c, bool tras)
        {
            float w = t * 0.6f, h = t * 0.78f, d = tras ? -1 : 1;
            using (var b = new SolidBrush(c))
                for (int i = 0; i < 2; i++)
                {
                    float x0 = cx + d * (i == 0 ? -w : 0);
                    Triangulo(b, new PointF(x0, cy - h / 2), new PointF(x0 + d * w, cy), new PointF(x0, cy + h / 2));
                }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            ritmo = 0;
            tCrono.Stop();
            copiados.Parar();
            if (faixa != null) { faixa.Dispose(); faixa = null; }
            LiberarTela();
            base.OnFormClosed(e);
        }
    }
}
