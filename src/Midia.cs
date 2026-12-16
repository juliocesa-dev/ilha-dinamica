using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

#pragma warning disable 4014   // comandos de play/pausa: não precisa esperar a resposta

namespace IlhaDinamica
{
    // Lê o que está tocando pelo controle de mídia do Windows (o mesmo do painel de volume):
    // Spotify, Chrome/Edge/Firefox (YouTube, Spotify Web...), Media Player etc.
    sealed class Midia
    {
        public bool Tem, Tocando, TemTempo, PodeProx = true, PodeAnt = true, PodeBuscar;
        public string Titulo = "", Artista = "", App = "";
        public Bitmap Capa;
        public byte[] CapaOriginal;   // arquivo da capa como veio (poucos KB): o player com a capa de fundo usa a resolução cheia
        public Color Cor = Color.FromArgb(235, 235, 240);
        public event Action<bool> Mudou;   // true = trocou a música
        public int Quantas;   // sessões de mídia abertas no Windows (2 ou mais: o player mostra a troca de app)
        string fixada;        // app escolhido na troca (AUMID): a ilha fica nele enquanto ele existir

        TimeSpan pos, dur, inicio;
        DateTimeOffset posQuando;
        GlobalSystemMediaTransportControlsSessionManager man;
        GlobalSystemMediaTransportControlsSession ses;
        SynchronizationContext ctx;
        int versao, agendado;
        string chave = "";

        // A capa: o navegador costuma avisar o título novo ANTES da imagem nova. Por isso a capa é
        // relida a cada aviso de mudança (propsVer) e mais duas vezes logo depois de trocar de
        // música; só é decodificada de novo se os bytes mudaram (capaHash).
        int propsVer, capaPropsVer = -1;
        string capaHash = "";
        System.Threading.Timer reconferir1, reconferir2;

        TypedEventHandler<GlobalSystemMediaTransportControlsSession, MediaPropertiesChangedEventArgs> hProps;
        TypedEventHandler<GlobalSystemMediaTransportControlsSession, PlaybackInfoChangedEventArgs> hPlay;
        TypedEventHandler<GlobalSystemMediaTransportControlsSession, TimelinePropertiesChangedEventArgs> hTempo;

        public async void Iniciar()
        {
            ctx = SynchronizationContext.Current;
            hProps = (a, b) => { Interlocked.Increment(ref propsVer); Agendar(); };
            hPlay = (a, b) => Agendar();
            hTempo = (a, b) => Agendar();
            try
            {
                man = await W.Op(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
                man.CurrentSessionChanged += (a, b) => Agendar();
                man.SessionsChanged += (a, b) => Agendar();
                Atualizar();
            }
            catch { }
        }

        void Agendar()
        {
            if (Interlocked.Exchange(ref agendado, 1) == 1) return;
            ctx.Post(_ => { agendado = 0; Atualizar(); }, null);
        }

        static bool Tocando_(GlobalSystemMediaTransportControlsSession s)
        {
            try { return s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
            catch { return false; }
        }

        // O app escolhido na troca, se ainda existe. Senão prefere a sessão que está tocando; se nenhuma
        // toca, a "atual" do Windows. Obs.: abas do mesmo navegador chegam como UMA sessão (o navegador
        // escolhe qual aba mostra), então a troca só aparece com apps diferentes (ex.: Spotify e Chrome).
        GlobalSystemMediaTransportControlsSession Escolher()
        {
            var todas = man.GetSessions();
            Quantas = todas.Count;
            if (fixada != null)
            {
                foreach (var s in todas) if (s.SourceAppUserModelId == fixada) return s;
                fixada = null;   // o app escolhido fechou: volta ao automático
            }
            var cur = man.GetCurrentSession();
            if (cur != null && Tocando_(cur)) return cur;
            foreach (var s in todas) if (Tocando_(s)) return s;
            if (cur != null) return cur;
            return todas.Count > 0 ? todas[0] : null;
        }

        void Trocar(GlobalSystemMediaTransportControlsSession s)
        {
            if (ses != null)
            {
                try { ses.MediaPropertiesChanged -= hProps; ses.PlaybackInfoChanged -= hPlay; ses.TimelinePropertiesChanged -= hTempo; } catch { }
            }
            ses = s;
            if (ses != null)
            {
                try { ses.MediaPropertiesChanged += hProps; ses.PlaybackInfoChanged += hPlay; ses.TimelinePropertiesChanged += hTempo; } catch { }
            }
        }

        async void Atualizar()
        {
            if (man == null) return;
            int v = ++versao;
            try
            {
                var s = Escolher();
                if (!ReferenceEquals(s, ses)) Trocar(s);
                if (s == null)
                {
                    bool tinha = Tem;
                    Tem = false; Tocando = false; chave = "";
                    if (tinha && Mudou != null) Mudou(false);
                    return;
                }

                var info = s.GetPlaybackInfo();
                Tocando = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                var c = info.Controls;
                PodeProx = c.IsNextEnabled; PodeAnt = c.IsPreviousEnabled; PodeBuscar = c.IsPlaybackPositionEnabled;

                var tl = s.GetTimelineProperties();
                dur = tl.EndTime - tl.StartTime; inicio = tl.StartTime;
                pos = tl.Position - tl.StartTime;
                posQuando = tl.LastUpdatedTime;
                TemTempo = dur.TotalSeconds >= 1;

                App = Nomes.DeAumid(s.SourceAppUserModelId);

                int pv = propsVer;
                var p = await W.Op(s.TryGetMediaPropertiesAsync());
                if (v != versao) return;

                string titulo = Linha(p.Title), artista = Linha(string.IsNullOrEmpty(p.Artist) ? p.AlbumTitle : p.Artist);
                string k = s.SourceAppUserModelId + "|" + titulo + "|" + artista;
                bool trocou = k != chave;
                if (trocou || (Capa == null && p.Thumbnail != null && capaHash == "") || pv != capaPropsVer)
                {
                    byte[] bytes = null;
                    if (p.Thumbnail != null)
                    {
                        try { bytes = await LerBytes(p.Thumbnail); } catch { }
                        if (v != versao) return;
                    }
                    string h = Hash(bytes);
                    if (h != capaHash)
                    {
                        Bitmap nova = null;
                        if (bytes != null) try { nova = Decodificar(bytes); } catch { }
                        var velha = Capa;
                        Capa = nova;
                        CapaOriginal = nova != null ? bytes : null;
                        Cor = nova != null ? CorDe(nova) : Color.FromArgb(235, 235, 240);
                        capaHash = nova != null ? h : "";
                        if (velha != null && !ReferenceEquals(velha, nova)) velha.Dispose();
                    }
                    capaPropsVer = pv;
                }
                if (trocou)
                {
                    chave = k;
                    Titulo = titulo;
                    Artista = artista;
                    Reconferir();
                }
                Tem = Titulo.Length > 0 || Tocando;
                if (Mudou != null) Mudou(trocou);
            }
            catch { }
        }

        public TimeSpan Duracao { get { return dur; } }

        // Títulos de sites às vezes vêm com quebra de linha (no Twitter/X o título é o texto do tweet),
        // e o desenho do Windows quebra a linha mesmo pedindo uma só: as linhas ficavam uma sobre a
        // outra. Aqui tudo vira uma linha: quebras, tabs e caracteres invisíveis viram um espaço.
        public static string LinhaTeste(string t) { return Linha(t); }   // --retratos
        static string Linha(string t)
        {
            if (string.IsNullOrEmpty(t)) return "";
            var sb = new System.Text.StringBuilder(t.Length);
            bool espaco = false;
            foreach (char c in t)
            {
                bool branco = char.IsWhiteSpace(c) || char.IsControl(c) || c == '\u200B' || c == '\u200E' || c == '\u200F' ||
                              c == '\u2028' || c == '\u2029' || c == '\uFEFF';
                if (branco) { if (sb.Length > 0) espaco = true; continue; }
                if (espaco) { sb.Append(' '); espaco = false; }
                sb.Append(c);
            }
            string r = sb.ToString();
            return r.Length > 300 ? r.Substring(0, 300) : r;
        }

        // só para o modo de teste (--retratos)
        public void Simular(string titulo, string artista, string app, Bitmap capa, Color cor, bool tocando, double durS, double posS)
        {
            Tem = true; Titulo = titulo; Artista = artista; App = app; Capa = capa; CapaOriginal = null; Cor = cor; Tocando = false;
            dur = TimeSpan.FromSeconds(durS); pos = TimeSpan.FromSeconds(posS); posQuando = DateTimeOffset.Now; TemTempo = true; PodeBuscar = true;
            Tocando = tocando;
        }

        public TimeSpan PosicaoAgora()
        {
            var p = pos;
            if (Tocando && posQuando.Year > 2000) p += DateTimeOffset.Now - posQuando;
            if (p < TimeSpan.Zero) p = TimeSpan.Zero;
            if (p > dur) p = dur;
            return p;
        }

        public void PlayPause()
        {
            if (ses == null) return;
            try { ses.TryTogglePlayPauseAsync(); Tocando = !Tocando; if (Mudou != null) Mudou(false); } catch { }
        }
        // vai para um ponto da música/vídeo (clique ou arrasto na barra, botões de 10 s)
        public void Buscar(TimeSpan alvo)
        {
            if (ses == null || !TemTempo) return;
            if (alvo > dur - TimeSpan.FromSeconds(1)) alvo = dur - TimeSpan.FromSeconds(1);
            if (alvo < TimeSpan.Zero) alvo = TimeSpan.Zero;
            try
            {
                ses.TryChangePlaybackPositionAsync((inicio + alvo).Ticks);
                pos = alvo; posQuando = DateTimeOffset.Now;   // a barra já pula, sem esperar o app responder
            }
            catch { }
        }
        public void Pular(double segundos) { Buscar(PosicaoAgora() + TimeSpan.FromSeconds(segundos)); }

        public void Proxima() { if (ses != null) try { ses.TrySkipNextAsync(); } catch { } }

        // passa para o próximo app com mídia e fica nele (pílula de troca do player)
        public void TrocarApp()
        {
            if (man == null) return;
            try
            {
                var todas = man.GetSessions();
                if (todas.Count < 2) return;
                int i = -1;
                for (int k = 0; k < todas.Count; k++)
                    if (ses != null && todas[k].SourceAppUserModelId == ses.SourceAppUserModelId) { i = k; break; }
                fixada = todas[(i + 1) % todas.Count].SourceAppUserModelId;
                Atualizar();
            }
            catch { }
        }
        public void Anterior() { if (ses != null) try { ses.TrySkipPreviousAsync(); } catch { } }

        // relê a capa 1,2 s e 3,5 s depois de trocar de música (caso a imagem chegue atrasada)
        void Reconferir()
        {
            if (reconferir1 != null) reconferir1.Dispose();
            if (reconferir2 != null) reconferir2.Dispose();
            TimerCallback cb = _ => { Interlocked.Increment(ref propsVer); Agendar(); };
            reconferir1 = new System.Threading.Timer(cb, null, 1200, Timeout.Infinite);
            reconferir2 = new System.Threading.Timer(cb, null, 3500, Timeout.Infinite);
        }

        static async Task<byte[]> LerBytes(IRandomAccessStreamReference r)
        {
            using (var st = await W.Op(r.OpenReadAsync()))
            {
                ulong n = st.Size;
                if (n == 0 || n > 16 * 1024 * 1024) return null;
                using (var dr = new DataReader(st))
                {
                    await W.Op(dr.LoadAsync((uint)n));
                    var b = new byte[n];
                    dr.ReadBytes(b);
                    return b;
                }
            }
        }

        static Bitmap Decodificar(byte[] b)
        {
            using (var ms = new MemoryStream(b))
            using (var img = Image.FromStream(ms))
                return Quadrada(img, 160);
        }

        // impressão digital dos bytes da imagem (FNV-1a), para saber se a capa mudou
        static string Hash(byte[] b)
        {
            if (b == null) return "";
            uint h = 2166136261;
            for (int i = 0; i < b.Length; i++) { h ^= b[i]; h *= 16777619; }
            return b.Length + ":" + h;
        }

        // Recorta o centro (capas de vídeo são 16:9) e reduz para um quadrado pequeno.
        static Bitmap Quadrada(Image img, int px)
        {
            int lado = Math.Min(img.Width, img.Height);
            var src = new Rectangle((img.Width - lado) / 2, (img.Height - lado) / 2, lado, lado);
            var bmp = new Bitmap(px, px, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(img, new Rectangle(0, 0, px, px), src, GraphicsUnit.Pixel);
            }
            return bmp;
        }

        // Cor de destaque tirada da capa (pinta o equalizador, como no iPhone).
        static Color CorDe(Bitmap b)
        {
            using (var t = new Bitmap(12, 12))
            {
                using (var g = Graphics.FromImage(t))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.DrawImage(b, 0, 0, 12, 12);
                }
                double r = 0, gg = 0, bl = 0, peso = 0, satMedia = 0;
                for (int y = 0; y < 12; y++)
                    for (int x = 0; x < 12; x++)
                    {
                        var c = t.GetPixel(x, y);
                        double s = c.GetSaturation(), l = c.GetBrightness();
                        double w = s * s * Math.Max(0.05, 1 - Math.Abs(l - 0.5) * 1.6) + 0.002;
                        r += c.R * w; gg += c.G * w; bl += c.B * w; peso += w; satMedia += s * Math.Max(0, 1 - Math.Abs(l - 0.5) * 2);
                    }
                satMedia /= 144;
                if (satMedia < 0.08) return Color.FromArgb(235, 235, 240);
                var m = Color.FromArgb((int)(r / peso), (int)(gg / peso), (int)(bl / peso));
                return Hsl(m.GetHue(), Math.Max(0.6, m.GetSaturation()), 0.66);
            }
        }

        static Color Hsl(double h, double s, double l)
        {
            double c = (1 - Math.Abs(2 * l - 1)) * s, hp = h / 60.0, x = c * (1 - Math.Abs(hp % 2 - 1));
            double r = 0, g = 0, b = 0;
            if (hp < 1) { r = c; g = x; } else if (hp < 2) { r = x; g = c; } else if (hp < 3) { g = c; b = x; }
            else if (hp < 4) { g = x; b = c; } else if (hp < 5) { r = x; b = c; } else { r = c; b = x; }
            double m = l - c / 2;
            return Color.FromArgb((int)((r + m) * 255), (int)((g + m) * 255), (int)((b + m) * 255));
        }
    }
}
