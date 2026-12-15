using System;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Text;

namespace IlhaDinamica
{
    // Timer (contagem regressiva) e cronômetro. Só guardam o tempo com Stopwatch: nada roda em
    // segundo plano. A ilha só redesenha (4 vezes por segundo) enquanto um deles está andando.
    sealed class Crono
    {
        public bool ModoTimer = true;   // aba escolhida na seção
        public TimeSpan Duracao;        // timer: tempo escolhido
        readonly Stopwatch tsw = new Stopwatch(), csw = new Stopwatch();
        public event Action Acabou;

        public bool TimerAndando { get { return tsw.IsRunning; } }
        public bool TimerUsado { get { return Duracao > TimeSpan.Zero; } }
        public TimeSpan Restante { get { var r = Duracao - tsw.Elapsed; return r < TimeSpan.Zero ? TimeSpan.Zero : r; } }
        public bool CronoAndando { get { return csw.IsRunning; } }
        public bool CronoUsado { get { return csw.ElapsedTicks > 0; } }
        public TimeSpan Decorrido { get { return csw.Elapsed; } }
        public bool Andando { get { return tsw.IsRunning || csw.IsRunning; } }

        public void Somar(TimeSpan t)
        {
            Duracao += t;
            var max = TimeSpan.FromHours(10);
            if (Duracao > max) Duracao = max;
        }

        public void TimerPlayPausa()
        {
            if (tsw.IsRunning) tsw.Stop();
            else if (Restante > TimeSpan.Zero) tsw.Start();
        }
        public void TimerZerar() { tsw.Reset(); Duracao = TimeSpan.Zero; }
        public void CronoPlayPausa() { if (csw.IsRunning) csw.Stop(); else csw.Start(); }
        public void CronoZerar() { csw.Reset(); }

        // chamado pelo relógio da ilha enquanto o timer anda
        public void Verificar()
        {
            if (!tsw.IsRunning || tsw.Elapsed < Duracao) return;
            tsw.Reset();   // volta a mostrar o tempo escolhido, pronto para repetir
            Tocar();
            if (Acabou != null) Acabou();
        }

        // ---------- aviso sonoro (gerado na hora, sem arquivo) ----------

        SoundPlayer player; MemoryStream som;

        void Tocar()
        {
            try
            {
                if (player != null) { player.Stop(); player.Dispose(); som.Dispose(); }
                som = Sino();
                player = new SoundPlayer(som);
                player.Play();
            }
            catch { }
        }

        // duas notas suaves (mi e dó), repetidas duas vezes
        static MemoryStream Sino()
        {
            const int taxa = 22050;
            double[] notas = { 1318.5, 1046.5, 1318.5, 1046.5 };
            const double passo = 0.3;
            int n = (int)(taxa * (passo * notas.Length + 0.7));
            var a = new double[n];
            for (int k = 0; k < notas.Length; k++)
            {
                int ini = (int)(k * passo * taxa);
                for (int i = 0; ini + i < n; i++)
                {
                    double t = i / (double)taxa;
                    double env = Math.Exp(-t * 5.5) * Math.Min(1, t * 300);
                    a[ini + i] += env * (0.75 * Math.Sin(2 * Math.PI * notas[k] * t) + 0.25 * Math.Sin(4 * Math.PI * notas[k] * t));
                }
            }
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + n * 2); w.Write(Encoding.ASCII.GetBytes("WAVE"));
            w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(taxa); w.Write(taxa * 2); w.Write((short)2); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(n * 2);
            for (int i = 0; i < n; i++) w.Write((short)Math.Max(-32768, Math.Min(32767, a[i] * 0.3 * 32767)));
            w.Flush();
            ms.Position = 0;
            return ms;
        }
    }
}
