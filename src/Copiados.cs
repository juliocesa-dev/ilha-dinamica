using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace IlhaDinamica
{
    sealed class ItemCopiado
    {
        public bool Imagem;
        public bool Video;            // gravação de tela (arquivo .mp4); Imagem fica false
        public string Texto;
        public string Caminho;        // imagem: arquivo PNG (cache próprio ou a pasta de capturas do Windows)
        public bool Proprio;          // o arquivo é do cache da ilha (pode apagar)
        public Bitmap Base;           // miniatura quadrada 160x160
        public int W, H;
        public DateTime Quando;
        public double CopiadoAte;     // mostra o "✓" depois de clicar
        public readonly ManualResetEvent Pronto = new ManualResetEvent(false);
        public readonly Dictionary<int, Bitmap> Cache = new Dictionary<int, Bitmap>();

        public void Liberar()
        {
            foreach (var b in Cache.Values) b.Dispose();
            Cache.Clear();
            if (Base != null) { Base.Dispose(); Base = null; }
            if (Proprio && Caminho != null)
            {
                string c = Caminho;
                ThreadPool.QueueUserWorkItem(_ => { Pronto.WaitOne(3000); try { File.Delete(c); } catch { } });
            }
        }
    }

    // Últimos textos e imagens copiados + capturas de tela (Win+Shift+S, PrtScn, Win+PrtScn).
    // Não fica perguntando: o Windows avisa quando a área de transferência muda (WM_CLIPBOARDUPDATE)
    // e quando aparece arquivo novo na pasta de capturas. Tudo fica só na memória e num cache
    // temporário, apagado ao iniciar. Senhas copiadas de gerenciadores de senha são ignoradas
    // (eles marcam a cópia para ficar fora do histórico).
    sealed class Copiados
    {
        public const int WM_CLIPBOARDUPDATE = 0x031D;
        const int Max = 10;
        public readonly List<ItemCopiado> Itens = new List<ItemCopiado>();
        public event Action Mudou;

        readonly string pasta = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IlhaDinamica", "copiados");
        Control dono;
        System.Windows.Forms.Timer atraso;
        FileSystemWatcher prints;
        DateTime ignorarAte;
        int tentativas;
        uint fmtExcluir, fmtIgnorar, fmtHistorico;

        public void Iniciar(Control dono)
        {
            this.dono = dono;
            try
            {
                if (Directory.Exists(pasta)) foreach (var f in Directory.GetFiles(pasta)) try { File.Delete(f); } catch { }
                Directory.CreateDirectory(pasta);
            }
            catch { }
            fmtExcluir = N.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
            fmtIgnorar = N.RegisterClipboardFormat("Clipboard Viewer Ignore");
            fmtHistorico = N.RegisterClipboardFormat("CanIncludeInClipboardHistory");
            atraso = new System.Windows.Forms.Timer { Interval = 90 };
            atraso.Tick += (a, b) => { atraso.Stop(); Ler(); };
            N.AddClipboardFormatListener(dono.Handle);
            VigiarPrints();
        }

        public bool Ativo { get { return dono != null; } }

        // desliga tudo (opção "Copiados" desmarcada): para de ouvir e esquece os itens
        public void Parar()
        {
            if (dono != null) { try { N.RemoveClipboardFormatListener(dono.Handle); } catch { } dono = null; }
            if (prints != null) { try { prints.EnableRaisingEvents = false; prints.Dispose(); } catch { } prints = null; }
            if (atraso != null) { atraso.Stop(); atraso.Dispose(); atraso = null; }
            PararGravacao();
            foreach (var i in Itens) i.Liberar();
            Itens.Clear();
        }

        // chamado pela janela quando chega WM_CLIPBOARDUPDATE
        public void Avisado()
        {
            if (atraso == null || DateTime.Now < ignorarAte) return;
            tentativas = 0;
            atraso.Stop(); atraso.Start();
        }

        void Ler()
        {
            try
            {
                if (N.IsClipboardFormatAvailable(fmtExcluir) || N.IsClipboardFormatAvailable(fmtIgnorar)) return;
                if (N.IsClipboardFormatAvailable(fmtHistorico))
                {
                    var ms = Clipboard.GetData("CanIncludeInClipboardHistory") as MemoryStream;
                    if (ms != null && ms.Length >= 4) { var b = new byte[4]; ms.Read(b, 0, 4); if (BitConverter.ToInt32(b, 0) == 0) return; }
                }
                if (Clipboard.ContainsText())
                {
                    string t = Clipboard.GetText();
                    if (string.IsNullOrWhiteSpace(t)) return;
                    if (t.Length > 20000) t = t.Substring(0, 20000);
                    var ja = Itens.Find(i => !i.Imagem && i.Texto == t);
                    if (ja != null) { Itens.Remove(ja); Itens.Insert(0, ja); ja.Quando = DateTime.Now; }
                    else Inserir(new ItemCopiado { Texto = t, Quando = DateTime.Now });
                    Avisar();
                    return;
                }
                if (Clipboard.ContainsImage())
                {
                    using (var img = Clipboard.GetImage())
                    {
                        if (img == null) return;
                        var it = new ItemCopiado
                        {
                            Imagem = true, W = img.Width, H = img.Height, Quando = DateTime.Now, Proprio = true,
                            Base = Miniatura(img, 160),
                            Caminho = Path.Combine(pasta, DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss.fff") + ".png")
                        };
                        var copia = new Bitmap(img);
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            try { copia.Save(it.Caminho, ImageFormat.Png); } catch { }
                            finally { copia.Dispose(); it.Pronto.Set(); }
                        });
                        Inserir(it);
                        Avisar();
                    }
                }
            }
            catch (ExternalException)
            {
                if (++tentativas < 4 && atraso != null) atraso.Start();   // outro programa está segurando a área de transferência
            }
            catch { }
        }

        void Inserir(ItemCopiado it)
        {
            Itens.Insert(0, it);
            while (Itens.Count > Max) { Itens[Itens.Count - 1].Liberar(); Itens.RemoveAt(Itens.Count - 1); }
        }

        void Avisar()
        {
            // depuração: com a variável ILHA_DEBUG definida, escreve a lista em %TEMP%\ilha_copiados.txt
            // (só o tipo e o tamanho de cada item: o conteúdo copiado nunca vai para o disco)
            if (Environment.GetEnvironmentVariable("ILHA_DEBUG") != null)
                try
                {
                    var linhas = new List<string>();
                    foreach (var i in Itens) linhas.Add(i.Video ? "[video" + (i.Base != null ? " com miniatura" : "") + "] " + i.Caminho : i.Imagem ? "[imagem " + i.W + "x" + i.H + "] " + i.Caminho : "[texto, " + i.Texto.Length + " caracteres]");   // nunca o texto em si
                    File.WriteAllLines(Path.Combine(Path.GetTempPath(), "ilha_copiados.txt"), linhas);
                }
                catch { }
            if (Mudou != null) Mudou();
        }

        // ---------- capturas de tela salvas em arquivo ----------

        void VigiarPrints()
        {
            try
            {
                var id = new Guid("b7bede81-df94-4682-a7d8-57a52620b86f");   // pasta "Capturas de Tela"
                IntPtr p;
                string dir = null;
                if (N.SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out p) == 0) { dir = Marshal.PtrToStringUni(p); Marshal.FreeCoTaskMem(p); }
                if (dir == null || !Directory.Exists(dir)) return;
                prints = new FileSystemWatcher(dir, "*.png") { NotifyFilter = NotifyFilters.FileName, IncludeSubdirectories = false };
                prints.Created += (a, e) =>
                {
                    string f = e.FullPath;
                    System.Threading.Timer t = null;
                    t = new System.Threading.Timer(_ => { t.Dispose(); try { dono.BeginInvoke((Action)(() => NovoPrint(f))); } catch { } }, null, 500, Timeout.Infinite);
                };
                prints.EnableRaisingEvents = true;
            }
            catch { }
        }

        void NovoPrint(string f)
        {
            if (dono == null) return;
            byte[] dados = null;
            for (int i = 0; i < 5 && dados == null; i++)
            {
                try { dados = File.ReadAllBytes(f); } catch { Thread.Sleep(150); }
            }
            if (dados == null) return;
            try
            {
                using (var ms = new MemoryStream(dados))
                using (var img = Image.FromStream(ms))
                {
                    // o mesmo print que acabou de chegar pela área de transferência: só aponta para o arquivo
                    var ult = Itens.Find(i => i.Imagem);
                    if (ult != null && (DateTime.Now - ult.Quando).TotalSeconds < 8 && ult.W == img.Width && ult.H == img.Height)
                    {
                        if (ult.Proprio) { string velho = ult.Caminho; ThreadPool.QueueUserWorkItem(_ => { ult.Pronto.WaitOne(3000); try { File.Delete(velho); } catch { } }); }
                        ult.Caminho = f; ult.Proprio = false;
                        return;
                    }
                    var it = new ItemCopiado { Imagem = true, W = img.Width, H = img.Height, Quando = DateTime.Now, Caminho = f, Proprio = false, Base = Miniatura(img, 160) };
                    it.Pronto.Set();
                    Inserir(it);
                    Avisar();
                }
            }
            catch { }
        }

        // ---------- gravação de tela ----------
        // Depois do botão "Gravar", vigia a pasta Vídeos (e subpastas) até aparecer o .mp4 da gravação.
        // Fora disso não vigia nada. Desiste depois de 3 horas.

        FileSystemWatcher videos;
        System.Windows.Forms.Timer videosFim;
        public event Action<ItemCopiado> GravacaoPronta;
        public bool EsperandoGravacao { get { return videos != null; } }

        public void EsperarGravacao()
        {
            PararGravacao();
            try
            {
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                videos = new FileSystemWatcher(dir, "*.mp4") { NotifyFilter = NotifyFilters.FileName, IncludeSubdirectories = true };
                FileSystemEventHandler criado = (a, e) => VideoNovo(e.FullPath);
                videos.Created += criado;
                videos.Renamed += (a, e) => { if (e.FullPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) VideoNovo(e.FullPath); };
                videos.EnableRaisingEvents = true;
                videosFim = new System.Windows.Forms.Timer { Interval = 3 * 3600 * 1000 };
                videosFim.Tick += (a, b) => PararGravacao();
                videosFim.Start();
            }
            catch { PararGravacao(); }
        }

        public void PararGravacao()
        {
            if (videos != null) { try { videos.EnableRaisingEvents = false; videos.Dispose(); } catch { } videos = null; }
            if (videosFim != null) { videosFim.Stop(); videosFim.Dispose(); videosFim = null; }
        }

        // o arquivo aparece no começo e é escrito até o fim: espera ele ficar livre (até 15 min)
        void VideoNovo(string f)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var limite = DateTime.Now.AddMinutes(15);
                long tam = -1;
                while (DateTime.Now < limite)
                {
                    Thread.Sleep(1000);
                    try
                    {
                        var fi = new FileInfo(f);
                        if (!fi.Exists) return;
                        if (fi.Length > 0 && fi.Length == tam)
                            using (File.Open(f, FileMode.Open, FileAccess.Read, FileShare.None)) { break; }
                        tam = fi.Length;
                    }
                    catch { }
                }
                var d = dono;
                if (d == null) return;
                try { d.BeginInvoke((Action)(() => VideoPronto(f))); } catch { }
            });
        }

        void VideoPronto(string f)
        {
            if (dono == null || videos == null) return;
            if (Itens.Exists(i => i.Video && i.Caminho == f)) return;
            var it = new ItemCopiado { Video = true, Caminho = f, Quando = DateTime.Now, Proprio = false, Base = Gravador.Miniatura(f, 160) };
            it.Pronto.Set();
            Inserir(it);
            PararGravacao();
            Avisar();
            if (GravacaoPronta != null) GravacaoPronta(it);
        }

        // ---------- usar / arrastar ----------

        public void Copiar(ItemCopiado it)
        {
            try
            {
                ignorarAte = DateTime.Now.AddMilliseconds(500);
                if (it.Video)
                {
                    if (!File.Exists(it.Caminho)) return;
                    var dv = new DataObject();
                    dv.SetFileDropList(new StringCollection { it.Caminho });
                    Clipboard.SetDataObject(dv, true);
                }
                else if (!it.Imagem) Clipboard.SetText(it.Texto);
                else
                {
                    it.Pronto.WaitOne(2000);
                    using (var ms = new MemoryStream(File.ReadAllBytes(it.Caminho)))
                    using (var img = Image.FromStream(ms))
                    {
                        var d = new DataObject();
                        d.SetImage(new Bitmap(img));
                        d.SetFileDropList(new StringCollection { it.Caminho });
                        Clipboard.SetDataObject(d, true);
                    }
                }
                Itens.Remove(it); Itens.Insert(0, it);
            }
            catch { }
        }

        public DataObject Dados(ItemCopiado it)
        {
            var d = new DataObject();
            if (it.Video)
            {
                if (!File.Exists(it.Caminho)) return null;
                d.SetFileDropList(new StringCollection { it.Caminho });
            }
            else if (!it.Imagem) d.SetText(it.Texto);
            else
            {
                it.Pronto.WaitOne(2000);
                if (!File.Exists(it.Caminho)) return null;
                d.SetFileDropList(new StringCollection { it.Caminho });
            }
            return d;
        }

        // recorte quadrado do centro, reduzido com boa qualidade
        public static Bitmap Miniatura(Image img, int px)
        {
            int lado = Math.Min(img.Width, img.Height);
            var src = new Rectangle((img.Width - lado) / 2, (img.Height - lado) / 2, lado, lado);
            var bmp = new Bitmap(px, px, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            using (var ia = new ImageAttributes())
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                ia.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(img, new Rectangle(0, 0, px, px), src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel, ia);
            }
            return bmp;
        }
    }
}
