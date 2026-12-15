using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace IlhaDinamica
{
    // "Reservar espaço no topo": registra uma barra (AppBar) na borda de cima do monitor,
    // do mesmo jeito que a barra de tarefas reserva a borda de baixo. As janelas maximizadas
    // passam a começar abaixo da ilha, como no Mac (onde a barra de menu guarda o espaço do notch).
    sealed class Faixa : NativeWindow, IDisposable
    {
        const int WM_AVISO = 0x8005;
        bool ativa;
        N.RECT mon;
        int altura;

        public Faixa()
        {
            CreateHandle(new CreateParams { Caption = "IlhaDinamica.Faixa", Style = unchecked((int)0x80000000), ExStyle = 0x80 });
        }

        public void Aplicar(bool ligar, N.RECT monitor, int alturaPx)
        {
            if (!ligar) { Remover(); return; }
            if (!ativa)
            {
                var d = Dados(); d.uCallbackMessage = WM_AVISO;
                N.SHAppBarMessage(0, ref d);   // ABM_NEW
                ativa = true;
            }
            mon = monitor; altura = alturaPx;
            Posicionar();
        }

        void Posicionar()
        {
            var d = Dados();
            d.uEdge = 1;   // ABE_TOP
            d.rc = new N.RECT { L = mon.L, T = mon.T, R = mon.R, B = mon.T + altura };
            N.SHAppBarMessage(2, ref d);   // ABM_QUERYPOS
            d.rc.B = d.rc.T + altura;
            N.SHAppBarMessage(3, ref d);   // ABM_SETPOS
        }

        public void Remover()
        {
            if (!ativa) return;
            var d = Dados();
            N.SHAppBarMessage(1, ref d);   // ABM_REMOVE
            ativa = false;
        }

        N.APPBARDATA Dados() { return new N.APPBARDATA { cbSize = Marshal.SizeOf(typeof(N.APPBARDATA)), hWnd = Handle }; }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_AVISO && ativa && (int)m.WParam == 1) Posicionar();   // ABN_POSCHANGED
            base.WndProc(ref m);
        }

        public void Dispose() { Remover(); DestroyHandle(); }
    }
}
