using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace IlhaDinamica
{
    sealed class Bateria { public string Nome, Glifo; public int Pct; public bool Receptor; public DateTime Quando; }

    // CPU, RAM, GPU (qualquer marca, pelo próprio Windows) e bateria dos dispositivos.
    // CPU/RAM/GPU só são lidos enquanto a seção "Sistema" está aberta. Os contadores de GPU
    // (~6 MB) são abertos ao entrar na seção e fechados pouco depois de sair dela.
    sealed class Sistema
    {
        public int Cpu = -1, Ram = -1, Gpu = -1, GpuTemp = -1;
        public bool TemUsoGpu = true, TemTempGpu = true;   // otimista até a primeira leitura; sem sensor, o anel some
        public List<Bateria> Baterias = new List<Bateria>();
        public bool BateriasLidas;
        public event Action Mudou;

        long ultIdle, ultTotal;
        double usadoEm;
        bool lendoBat;
        DateTime proxBat = DateTime.MinValue;
        SynchronizationContext ctx;

        public Sistema() { ctx = SynchronizationContext.Current; }

        // ---------- CPU / RAM / GPU ----------

        public bool LerBat;   // opção "Bateria dos dispositivos"

        public void EsquecerBaterias() { Baterias = new List<Bateria>(); BateriasLidas = false; }

        // uso = false: só as baterias (opção "Uso do PC" desligada)
        public void Amostrar(double agora, bool uso)
        {
            if (ctx == null) ctx = SynchronizationContext.Current;
            if (!uso) { if (DateTime.Now >= proxBat) LerBaterias(); return; }
            usadoEm = agora;
            long idle, kern, user;
            if (N.GetSystemTimes(out idle, out kern, out user))
            {
                long total = kern + user;   // o tempo de kernel já inclui o ocioso
                if (ultTotal > 0 && total > ultTotal)
                    Cpu = (int)Math.Round(100.0 * (1 - (double)(idle - ultIdle) / (total - ultTotal)));
                ultIdle = idle; ultTotal = total;
            }
            var m = new N.MEMSTATUS { dwLength = (uint)Marshal.SizeOf(typeof(N.MEMSTATUS)) };
            if (N.GlobalMemoryStatusEx(ref m)) Ram = (int)m.dwMemoryLoad;
            LerGpu();
            if (DateTime.Now >= proxBat) LerBaterias();
        }

        // fecha os contadores de GPU quando a seção ficou uns segundos fechada
        public void TalvezLiberar(double agora) { if (pdhQuery != IntPtr.Zero && !lendoGpu && agora - usadoEm > 5) LiberarGpu(); }

        // GPU de qualquer marca (NVIDIA, AMD, Intel) pelo próprio Windows, do jeito do Gerenciador de Tarefas:
        //  - uso: contadores "GPU Engine" (o motor mais ocupado da placa, somando todos os programas);
        //  - temperatura: D3DKMTQueryAdapterInfo(ADAPTERPERFDATA), em décimos de grau (WDDM 2.4+).
        // Não depende de programa de fabricante. Conferido em 14/12/2026 com a RTX do Júlio: 41 °C igual ao
        // nvidia-smi. A leitura roda fora da janela, porque abrir os contadores leva ~0,5 s na primeira vez.
        readonly object gpuTrava = new object();
        IntPtr pdhQuery, pdhCounter;
        volatile bool lendoGpu;
        bool semContador;

        void LerGpu()
        {
            if (lendoGpu || ctx == null) return;
            lendoGpu = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                int uso = -1, temp = -1;
                lock (gpuTrava)
                {
                    try { uso = UsoGpu(); } catch { }
                    try { temp = TempGpu(); } catch { }
                }
                ctx.Post(__ =>
                {
                    lendoGpu = false;
                    if (uso >= 0) Gpu = uso;
                    TemUsoGpu = !semContador;
                    GpuTemp = temp; TemTempGpu = temp >= 0;
                    if (Mudou != null) Mudou();
                }, null);
            });
        }

        // pdh.dll é carregada só enquanto a seção está aberta e descarregada ao fechar: carregada, ela segura
        // uns 6 MB mesmo com a consulta fechada; descarregada, sobra ~1 MB (medido em 16/12/2026).
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr LoadLibrary(string nome);
        [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr h, string nome);
        [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)] delegate int FAbrir(string src, IntPtr ud, out IntPtr q);
        [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)] delegate int FAdicionar(IntPtr q, string path, IntPtr ud, out IntPtr c);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int FConsulta(IntPtr q);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int FValores(IntPtr c, uint fmt, ref uint size, out uint count, IntPtr buf);
        IntPtr pdhDll;
        FAbrir PdhOpenQuery; FAdicionar PdhAddEnglishCounter; FConsulta PdhCollectQueryData, PdhCloseQuery; FValores PdhGetFormattedCounterArray;

        T Funcao<T>(string nome) where T : class
        {
            IntPtr f = GetProcAddress(pdhDll, nome);
            if (f == IntPtr.Zero) throw new EntryPointNotFoundException(nome);
            return Marshal.GetDelegateForFunctionPointer(f, typeof(T)) as T;
        }

        bool CarregarPdh()
        {
            if (pdhDll != IntPtr.Zero) return true;
            pdhDll = LoadLibrary("pdh.dll");
            if (pdhDll == IntPtr.Zero) return false;
            try
            {
                PdhOpenQuery = Funcao<FAbrir>("PdhOpenQueryW");
                PdhAddEnglishCounter = Funcao<FAdicionar>("PdhAddEnglishCounterW");
                PdhCollectQueryData = Funcao<FConsulta>("PdhCollectQueryData");
                PdhCloseQuery = Funcao<FConsulta>("PdhCloseQuery");
                PdhGetFormattedCounterArray = Funcao<FValores>("PdhGetFormattedCounterArrayW");
                return true;
            }
            catch { DescarregarPdh(); return false; }
        }

        void DescarregarPdh()
        {
            PdhOpenQuery = null; PdhAddEnglishCounter = null; PdhCollectQueryData = null; PdhCloseQuery = null; PdhGetFormattedCounterArray = null;
            if (pdhDll != IntPtr.Zero) { FreeLibrary(pdhDll); pdhDll = IntPtr.Zero; }
        }

        int UsoGpu()
        {
            if (semContador) return -1;
            if (pdhQuery == IntPtr.Zero)
            {
                if (!CarregarPdh()) { semContador = true; return -1; }
                if (PdhOpenQuery(null, IntPtr.Zero, out pdhQuery) != 0) { pdhQuery = IntPtr.Zero; DescarregarPdh(); semContador = true; return -1; }
                if (PdhAddEnglishCounter(pdhQuery, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out pdhCounter) != 0)
                { PdhCloseQuery(pdhQuery); pdhQuery = IntPtr.Zero; DescarregarPdh(); semContador = true; return -1; }
                PdhCollectQueryData(pdhQuery);   // contador de taxa: precisa de duas leituras
                Thread.Sleep(300);
            }
            if (PdhCollectQueryData(pdhQuery) != 0) return -1;
            uint tam = 0, n;
            PdhGetFormattedCounterArray(pdhCounter, 0x200, ref tam, out n, IntPtr.Zero);   // 0x200 = PDH_FMT_DOUBLE
            if (tam == 0) return -1;
            IntPtr buf = Marshal.AllocHGlobal((int)tam);
            try
            {
                if (PdhGetFormattedCounterArray(pdhCounter, 0x200, ref tam, out n, buf) != 0) return -1;
                // cada item: nome (ponteiro) + {status, valor double no deslocamento 16}; 24 bytes em 32 e 64 bits
                // nome: pid_1234_luid_0x..._0x..._phys_0_eng_3_engtype_3D -> soma por motor, fica com o maior
                var motores = new Dictionary<string, double>();
                for (int i = 0; i < n; i++)
                {
                    IntPtr item = buf + i * 24;
                    string nome = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                    double v = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item + 16));
                    if (nome == null || double.IsNaN(v)) continue;
                    int li = nome.IndexOf("luid_", StringComparison.Ordinal);
                    int ti = nome.IndexOf("_engtype_", StringComparison.Ordinal);
                    if (li < 0) continue;
                    string chave = ti > li ? nome.Substring(li, ti - li) : nome.Substring(li);
                    double acc; motores.TryGetValue(chave, out acc); motores[chave] = acc + v;
                }
                double maior = 0;
                foreach (var v in motores.Values) if (v > maior) maior = v;
                return (int)Math.Round(Math.Min(100, maior));
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        [StructLayout(LayoutKind.Sequential)] struct AdInfo { public uint h; public uint luidLo; public int luidHi; public uint fontes; public int precisa; }
        [StructLayout(LayoutKind.Sequential)] struct AdEnum { public uint n; public IntPtr p; }
        [StructLayout(LayoutKind.Sequential)] struct AdQuery { public uint h; public int tipo; public IntPtr dados; public uint tam; }
        [StructLayout(LayoutKind.Sequential)]
        struct AdPerf { public uint indice; public ulong memFreq, memFreqMax, memFreqMaxOC, memBanda, pcieBanda; public uint ventoinha, energia, temperatura; public byte forcado; }
        [StructLayout(LayoutKind.Sequential)] struct AdFechar { public uint h; }
        [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref AdEnum e);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref AdQuery q);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref AdFechar c);

        // a maior temperatura entre as placas de vídeo (a dedicada costuma ser a mais quente)
        static int TempGpu()
        {
            var e = new AdEnum();
            if (D3DKMTEnumAdapters2(ref e) != 0 || e.n == 0) return -1;
            int sz = Marshal.SizeOf(typeof(AdInfo)), tp = Marshal.SizeOf(typeof(AdPerf));
            e.p = Marshal.AllocHGlobal(sz * (int)e.n);
            IntPtr pb = Marshal.AllocHGlobal(tp);
            int melhor = -1;
            try
            {
                if (D3DKMTEnumAdapters2(ref e) != 0) return -1;
                for (int i = 0; i < e.n; i++)
                {
                    var a = (AdInfo)Marshal.PtrToStructure(e.p + i * sz, typeof(AdInfo));
                    Marshal.StructureToPtr(new AdPerf(), pb, false);
                    var q = new AdQuery { h = a.h, tipo = 62, dados = pb, tam = (uint)tp };   // 62 = KMTQAITYPE_ADAPTERPERFDATA
                    if (D3DKMTQueryAdapterInfo(ref q) == 0)
                    {
                        var pf = (AdPerf)Marshal.PtrToStructure(pb, typeof(AdPerf));
                        int t = (int)Math.Round(pf.temperatura / 10.0);
                        if (pf.temperatura > 0 && t < 150 && t > melhor) melhor = t;
                    }
                    var c = new AdFechar { h = a.h };
                    D3DKMTCloseAdapter(ref c);
                }
            }
            finally { Marshal.FreeHGlobal(pb); Marshal.FreeHGlobal(e.p); }
            return melhor;
        }

        void LiberarGpu()
        {
            lock (gpuTrava)
            {
                if (pdhQuery != IntPtr.Zero) { PdhCloseQuery(pdhQuery); pdhQuery = IntPtr.Zero; pdhCounter = IntPtr.Zero; }
                DescarregarPdh();
            }
            N.Enxugar();
        }

        // ---------- bateria (Bluetooth e o próprio PC) ----------
        // É a mesma informação que o Windows mostra em Configurações > Bluetooth e dispositivos.
        // Aparelhos com receptor USB: ver a classe Receptores lá embaixo.

        // leitura em segundo plano, para a seção já abrir com os valores: chamada a cada 20 s,
        // lê de novo se ainda não achou nada ou se a última leitura tem mais de 5 minutos
        DateTime ultimaLeitura = DateTime.MinValue;
        public bool Lendo { get { return lendoBat; } }
        public void Preaquecer()
        {
            if (ctx == null) ctx = SynchronizationContext.Current;
            if (Baterias.Count == 0 || (DateTime.Now - ultimaLeitura).TotalMinutes >= 5) LerBaterias();
        }

        void LerBaterias()
        {
            if (lendoBat || ctx == null || !LerBat) return;
            lendoBat = true;
            proxBat = DateTime.Now.AddSeconds(30);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var r = new List<Bateria>();
                try { Bluetooth(r); } catch { }
                try { Receptores.Ler(r); } catch { }
                try
                {
                    var ps = SystemInformation.PowerStatus;
                    if (ps.BatteryChargeStatus != BatteryChargeStatus.NoSystemBattery && ps.BatteryLifePercent <= 1f)
                        r.Insert(0, new Bateria { Nome = L.T("Este PC", "This PC"), Glifo = "", Pct = (int)Math.Round(ps.BatteryLifePercent * 100) });
                }
                catch { }
                ctx.Post(__ =>
                {
                    // receptor que não respondeu (aparelho dormindo): mantém o último valor por até 2 horas
                    foreach (var velha in Baterias)
                        if (velha.Receptor && !r.Exists(x => x.Nome == velha.Nome) && (DateTime.Now - velha.Quando).TotalHours < 2) r.Add(velha);
                    if (r.Count == 0) proxBat = DateTime.Now.AddSeconds(5);   // não achou nada: tenta de novo logo
                    lendoBat = false;
                    if (!LerBat) return;   // desligaram a opção enquanto lia
                    Baterias = r; BateriasLidas = true; ultimaLeitura = DateTime.Now;
                    if (Environment.GetEnvironmentVariable("ILHA_DEBUG") != null)
                        try
                        {
                            var l = new List<string>(); foreach (var b in r) l.Add(b.Nome + " " + b.Pct + "%");
                            System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ilha_baterias.txt"),
                                DateTime.Now.ToString("HH:mm:ss") + " " + (l.Count == 0 ? "nenhuma" : string.Join(", ", l)) + Environment.NewLine);
                        }
                        catch { }
                    if (Mudou != null) Mudou();
                }, null);
            });
        }

        static void Bluetooth(List<Bateria> r)
        {
            var kBat = new N.DEVPROPKEY { fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), pid = 2 };
            var kNome = new N.DEVPROPKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
            var kDesc = new N.DEVPROPKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 2 };
            IntPtr set = N.SetupDiGetClassDevs(IntPtr.Zero, null, IntPtr.Zero, 0x2 | 0x4);   // presentes, todas as classes
            if (set == IntPtr.Zero || set == (IntPtr)(-1)) return;
            try
            {
                var d = new N.DEVINFO { cbSize = Marshal.SizeOf(typeof(N.DEVINFO)) };
                var buf = new byte[512];
                for (uint i = 0; N.SetupDiEnumDeviceInfo(set, i, ref d); i++)
                {
                    uint tipo, req;
                    if (!N.SetupDiGetDeviceProperty(set, ref d, ref kBat, out tipo, buf, (uint)buf.Length, out req, 0) || req < 1) continue;
                    int pct = buf[0];
                    if (pct > 100) continue;
                    string nome = Texto(set, ref d, ref kNome, buf) ?? Texto(set, ref d, ref kDesc, buf) ?? L.T("Dispositivo", "Device");
                    if (r.Exists(b => b.Nome == nome)) continue;
                    r.Add(new Bateria { Nome = nome, Pct = pct, Glifo = GlifoDe(nome) });
                }
            }
            finally { N.SetupDiDestroyDeviceInfoList(set); }
        }

        static string Texto(IntPtr set, ref N.DEVINFO d, ref N.DEVPROPKEY k, byte[] buf)
        {
            uint tipo, req;
            if (!N.SetupDiGetDeviceProperty(set, ref d, ref k, out tipo, buf, (uint)buf.Length, out req, 0) || tipo != 0x12) return null;
            string s = Encoding.Unicode.GetString(buf, 0, (int)Math.Min(req, buf.Length)).TrimEnd('\0');
            return s.Length > 0 ? s : null;
        }

        static string GlifoDe(string nome)
        {
            string n = nome.ToLowerInvariant();
            if (n.Contains("fone") || n.Contains("head") || n.Contains("buds") || n.Contains("airpods") || n.Contains("ear") || n.Contains("audio") || n.Contains("hands-free")) return "";
            if (n.Contains("teclado") || n.Contains("keyboard") || n.Contains("keys")) return "";
            if (n.Contains("mouse")) return "";
            if (n.Contains("controller") || n.Contains("controle") || n.Contains("gamepad") || n.Contains("xbox") || n.Contains("dualsense")) return "";
            if (n.Contains("pen") || n.Contains("caneta")) return "";
            if (n.Contains("phone") || n.Contains("iphone") || n.Contains("galaxy") || n.Contains("celular")) return "";
            return "";
        }
    }

    // Aparelhos com receptor USB (2,4 GHz). Não existe um padrão: cada fabricante usa o seu
    // protocolo. A ilha só ESCUTA o que o receptor manda sozinho (nunca envia comando, para
    // não arriscar mudar a configuração do aparelho).
    //
    // Rapoo (VID 24AE): o receptor manda um relatório de estado a cada 3 a 5 s no canal FF00/02:
    //   07 20 02 B0 04 B0 04 01 38 00 03 01 00 16 [46] 00 02 02 [C1]
    //   byte 14 = bateria em % (0x46 = 70), último byte = tensão em passos de 20 mV (0xC1 = 3,86 V),
    //   descoberto em 14/12/2026 com o mouse do Júlio (as duas leituras batem entre si).
    static class Receptores
    {
        [StructLayout(LayoutKind.Sequential)] struct IFD { public int cbSize; public Guid g; public int flags; public IntPtr r; }
        [StructLayout(LayoutKind.Sequential)] struct ATTR { public int Size; public ushort Vid, Pid, Ver; }
        [StructLayout(LayoutKind.Sequential)]
        struct CAPS
        {
            public ushort Usage, UsagePage, InLen, OutLen, FeatLen;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] r;
            public ushort nLink, nInBtn, nInVal, nInData, nOutBtn, nOutVal, nOutData, nFeatBtn, nFeatVal, nFeatData;
        }
        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetAttributes(Microsoft.Win32.SafeHandles.SafeFileHandle h, ref ATTR a);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(Microsoft.Win32.SafeHandles.SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, ref CAPS c);
        [DllImport("setupapi.dll")] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr h, uint f);
        [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, uint i, ref IFD ifd);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref IFD ifd, IntPtr buf, int size, out int req, IntPtr di);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string n, uint a, uint sh, IntPtr sec, uint disp, uint fl, IntPtr t);

        public static void Ler(List<Bateria> r)
        {
            Guid g; HidD_GetHidGuid(out g);
            IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12);   // presentes, com interface
            if (set == IntPtr.Zero || set == (IntPtr)(-1)) return;
            try
            {
                var ifd = new IFD { cbSize = Marshal.SizeOf(typeof(IFD)) };
                for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref ifd); i++)
                {
                    int req;
                    SetupDiGetDeviceInterfaceDetail(set, ref ifd, IntPtr.Zero, 0, out req, IntPtr.Zero);
                    if (req <= 0) continue;
                    IntPtr buf = Marshal.AllocHGlobal(req);
                    string caminho;
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref ifd, buf, req, out req, IntPtr.Zero)) continue;
                        caminho = Marshal.PtrToStringUni(buf + 4);
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                    if (caminho.IndexOf("vid_24ae", StringComparison.OrdinalIgnoreCase) < 0) continue;   // só Rapoo, por enquanto
                    var b = LerRapoo(caminho);
                    if (b != null && !r.Exists(x => x.Nome == b.Nome)) r.Add(b);
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        static Bateria LerRapoo(string caminho)
        {
            using (var h = CreateFile(caminho, 0x80000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero))   // só leitura, assíncrono
            {
                if (h.IsInvalid) return null;
                IntPtr pp; var c = new CAPS();
                if (!HidD_GetPreparsedData(h, out pp)) return null;
                HidP_GetCaps(pp, ref c); HidD_FreePreparsedData(pp);
                if (c.UsagePage != 0xFF00 || c.Usage != 0x02 || c.InLen < 19) return null;
                using (var fs = new System.IO.FileStream(h, System.IO.FileAccess.Read, c.InLen, true))
                {
                    var dados = new byte[c.InLen];
                    var limite = DateTime.Now.AddSeconds(8);   // o receptor manda a cada 3 a 5 s
                    while (DateTime.Now < limite)
                    {
                        var ar = fs.BeginRead(dados, 0, dados.Length, null, null);
                        int falta = (int)Math.Max(1, (limite - DateTime.Now).TotalMilliseconds);
                        if (!ar.AsyncWaitHandle.WaitOne(falta)) return null;
                        int n = fs.EndRead(ar);
                        if (n >= 19 && dados[0] == 0x07 && dados[1] == 0x20 && dados[14] <= 100)
                            return new Bateria { Nome = "Mouse Rapoo", Pct = dados[14], Glifo = "\uE962", Receptor = true, Quando = DateTime.Now };
                    }
                }
            }
            return null;
        }
    }
}
