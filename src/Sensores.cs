using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Microsoft.Win32;

namespace IlhaDinamica
{
    // Microfone e câmera em uso. O Windows anota no registro quem está usando
    // (é de onde vem o ícone de microfone da barra de tarefas). A ilha não fica
    // perguntando: espera o Windows avisar que o registro mudou.
    sealed class Privacidade
    {
        const string Base = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";
        public List<string> Mic = new List<string>(), Cam = new List<string>();
        public event Action<List<string>, List<string>> Mudou;   // apps que acabaram de ligar mic / câmera
        SynchronizationContext ctx;

        public void Iniciar()
        {
            ctx = SynchronizationContext.Current;
            Mic = Ativos("microphone");
            Cam = Ativos("webcam");
            var t = new Thread(Laco) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "privacidade" };
            t.Start();
        }

        void Laco()
        {
            RegistryKey km = null, kc = null;
            var em = new AutoResetEvent(false);
            var ec = new AutoResetEvent(false);
            bool armarM = true, armarC = true;
            while (true)
            {
                try
                {
                    if (km == null) { km = Registry.CurrentUser.OpenSubKey(Base + "microphone"); armarM = true; }
                    if (kc == null) { kc = Registry.CurrentUser.OpenSubKey(Base + "webcam"); armarC = true; }
                    if (km != null && armarM) N.RegNotifyChangeKeyValue(km.Handle, true, 1 | 4, em.SafeWaitHandle, true);
                    if (kc != null && armarC) N.RegNotifyChangeKeyValue(kc.Handle, true, 1 | 4, ec.SafeWaitHandle, true);
                    int i = WaitHandle.WaitAny(new WaitHandle[] { em, ec }, 30000);
                    armarM = i == 0; armarC = i == 1;
                    Thread.Sleep(120);   // junta várias mudanças seguidas numa só
                    var m = Ativos("microphone");
                    var c = Ativos("webcam");
                    ctx.Post(_ => Aplicar(m, c), null);
                }
                catch
                {
                    Thread.Sleep(5000);
                    km = null; kc = null;
                }
            }
        }

        void Aplicar(List<string> m, List<string> c)
        {
            var nm = new List<string>(); var nc = new List<string>();
            foreach (var a in m) if (!Mic.Contains(a)) nm.Add(a);
            foreach (var a in c) if (!Cam.Contains(a)) nc.Add(a);
            bool mudou = nm.Count > 0 || nc.Count > 0 || m.Count != Mic.Count || c.Count != Cam.Count;
            Mic = m; Cam = c;
            if (mudou && Mudou != null) Mudou(nm, nc);
        }

        static List<string> Ativos(string cap)
        {
            var r = new List<string>();
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(Base + cap))
                {
                    if (k == null) return r;
                    Varre(k, r, false);
                    using (var np = k.OpenSubKey("NonPackaged")) if (np != null) Varre(np, r, true);
                }
            }
            catch { }
            return r;
        }

        static void Varre(RegistryKey k, List<string> r, bool np)
        {
            foreach (var n in k.GetSubKeyNames())
            {
                if (!np && n == "NonPackaged") continue;
                try
                {
                    using (var sk = k.OpenSubKey(n))
                    {
                        if (sk == null) continue;
                        object a = sk.GetValue("LastUsedTimeStart"), b = sk.GetValue("LastUsedTimeStop");
                        if (a is long && b is long && (long)a > 0 && (long)b == 0)
                        {
                            string nome = Nomes.DeChave(n, np);
                            if (!r.Contains(nome)) r.Add(nome);
                        }
                    }
                }
                catch { }
            }
        }
    }

    // Eventos do Windows: troca de janela em primeiro plano e notificação (toast) aparecendo.
    sealed class Eventos
    {
        public event Action PrimeiroPlano, Notificacao;
        N.WinEventProc proc;
        readonly Dictionary<uint, bool> pidShell = new Dictionary<uint, bool>();
        DateTime ultima = DateTime.MinValue;

        public void Iniciar()
        {
            proc = Chamada;
            const uint fora = 0x0000 | 0x0002;   // WINEVENT_OUTOFCONTEXT | SKIPOWNPROCESS
            N.SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, proc, 0, 0, fora);   // janela em primeiro plano
            N.SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, proc, 0, 0, fora);   // janela mostrada
            N.SetWinEventHook(0x8018, 0x8018, IntPtr.Zero, proc, 0, 0, fora);   // janela "descoberta" (os toasts do Windows 11 usam isso)
        }

        void Chamada(IntPtr hook, uint ev, IntPtr hwnd, int idObj, int idChild, uint th, uint t)
        {
            if (ev == 0x0003) { if (PrimeiroPlano != null) PrimeiroPlano(); return; }
            if (idObj != 0 || hwnd == IntPtr.Zero) return;
            if (N.Classe(hwnd) != "Windows.UI.Core.CoreWindow") return;
            string tit = N.Titulo(hwnd).ToLowerInvariant();
            // "Nova notificação" / "New notification" / "Nueva notificación"...
            if (tit.IndexOf("notif") < 0) return;
            if (tit.IndexOf("central") >= 0 || tit.IndexOf("center") >= 0 || tit.IndexOf("centre") >= 0 || tit.IndexOf("centro") >= 0) return;
            if (N.GetForegroundWindow() == hwnd) return;   // foi a pessoa que abriu, não é notificação chegando
            uint pid; N.GetWindowThreadProcessId(hwnd, out pid);
            bool ehShell;
            if (!pidShell.TryGetValue(pid, out ehShell))
            {
                string exe = Path.GetFileName(N.Executavel(pid)).ToLowerInvariant();
                ehShell = exe == "shellexperiencehost.exe" || exe == "shellhost.exe" || exe == "explorer.exe";
                pidShell[pid] = ehShell;
            }
            if (!ehShell) return;
            if ((DateTime.Now - ultima).TotalSeconds < 1.5) return;
            ultima = DateTime.Now;
            if (Notificacao != null) Notificacao();
        }
    }
}
