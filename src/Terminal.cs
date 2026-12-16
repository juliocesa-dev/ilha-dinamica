using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace IlhaDinamica
{
    // Seção "Terminal": cada comando roda num powershell.exe que abre só para ele e fecha no fim.
    // Parado, não existe processo nenhum; a seção só guarda as últimas linhas da saída. A pasta
    // atual passa de um comando para o outro (o script devolve a pasta no fim), então "cd" funciona.
    sealed class Terminal
    {
        public const int MaxLinhas = 300;

        // Tipo: 0 saída, 1 erro, 2 comando digitado. Continua: pedaço de uma linha comprida que foi
        // quebrada na largura da ilha (ao copiar, junta de volta sem a quebra).
        public sealed class Linha { public string Texto; public int Tipo; public bool Continua; }

        public readonly List<Linha> Linhas = new List<Linha>();
        public readonly List<string> Historico = new List<string>();
        // comandos ainda não gravados no histórico do PowerShell (vão no "Abrir no Terminal")
        public readonly List<string> ParaHistorico = new List<string>();
        // quantas linhas já saíram do começo da lista (o índice "absoluto" de uma linha é Base + i,
        // e não muda quando as antigas são descartadas; a seleção usa esse índice)
        public int Base;
        public string Pasta = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        public int Colunas = 60;
        public event Action Mudou;

        readonly object trava = new object();
        Process proc;

        public bool Rodando { get { lock (trava) return proc != null; } }

        // O script roda o comando como se fosse digitado no console e, no fim, devolve a pasta atual
        // numa linha marcada com \x01. Os erros (do PowerShell e o stderr dos programas) entram na
        // mesma saída, na ordem certa, só com a mensagem e marcados com \x02 (o formato padrão do
        // erro ocupa 6 linhas e, com a saída redirecionada, vinha em XML). A saída sai na página de
        // código do console (a mesma que os programas de linha de comando usam), e é lida com ela.
        const string Script =
            "$ProgressPreference='SilentlyContinue'\n" +
            "function Msg($e) { $m = ($e.ToString() -replace '\\s*\\r?\\n\\s*', ' ').Trim(); " +
            "if ($m -eq 'System.Management.Automation.RemoteException') { $m = '' }; " +   // linha vazia do stderr no PowerShell 5.1
            "$c = $e.InvocationInfo.MyCommand.Name; " +
            "if ($c -and $e.FullyQualifiedErrorId -ne 'NativeCommandError' -and $e.FullyQualifiedErrorId -ne 'NativeCommandErrorMessage') { $m = \"${c}: $m\" }; " +
            "[string][char]2 + $m }\n" +
            "try { & { Invoke-Expression $env:ILHA_CMD } 2>&1 | ForEach-Object { if ($_ -is [Management.Automation.ErrorRecord]) { Msg $_ } else { $_ } } | Out-String -Stream -Width $env:ILHA_COLS }\n" +
            "catch { Msg $_ }\n" +
            "finally { [Console]::Out.WriteLine([string][char]1 + (Get-Location).ProviderPath) }\n";

        public void Executar(string cmd)
        {
            cmd = (cmd ?? "").Trim();
            if (cmd.Length == 0 || Rodando) return;
            if (Historico.Count == 0 || Historico[Historico.Count - 1] != cmd) Historico.Add(cmd);
            if (Historico.Count > 50) Historico.RemoveAt(0);
            string baixo = cmd.ToLowerInvariant();
            if (baixo == "cls" || baixo == "clear" || baixo == "clear-host") { Limpar(); return; }
            if (baixo == "exit") return;

            Adicionar(cmd, 2);
            lock (trava) { ParaHistorico.Add(cmd); if (ParaHistorico.Count > 200) ParaHistorico.RemoveAt(0); }
            try
            {
                var enc = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
                var psi = new ProcessStartInfo("powershell.exe",
                    "-NoLogo -NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(Script)))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = enc,
                    StandardErrorEncoding = enc,
                    WorkingDirectory = System.IO.Directory.Exists(Pasta) ? Pasta : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                };
                psi.EnvironmentVariables["ILHA_CMD"] = cmd;
                psi.EnvironmentVariables["ILHA_COLS"] = Math.Max(30, Colunas).ToString(CultureInfo.InvariantCulture);
                var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
                p.OutputDataReceived += (a, e) =>
                {
                    if (e.Data == null) return;
                    if (e.Data.Length > 0 && e.Data[0] == '\x01') { Pasta = e.Data.Substring(1); Avisar(); }
                    else if (e.Data.Length > 0 && e.Data[0] == '\x02') Adicionar(e.Data.Substring(1), 1);
                    else Adicionar(e.Data, 0);
                };
                p.ErrorDataReceived += (a, e) => { if (e.Data != null) Adicionar(e.Data, 1); };
                p.Exited += (a, e) =>
                {
                    try { p.WaitForExit(); } catch { }   // espera as últimas linhas chegarem
                    lock (trava) { if (proc == p) proc = null; }
                    p.Dispose();
                    Avisar();
                };
                lock (trava) proc = p;
                p.Start();
                p.StandardInput.Close();   // comando que pede digitação recebe "fim" e termina, em vez de travar
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
            }
            catch (Exception e)
            {
                lock (trava) proc = null;
                Adicionar(L.T("não deu para abrir o PowerShell: ", "couldn't start PowerShell: ") + e.Message, 1);
            }
            Avisar();
        }

        // Ctrl+C: fecha o comando e o que ele abriu
        public void Parar()
        {
            int pid;
            lock (trava) { if (proc == null) return; try { pid = proc.Id; } catch { return; } }
            try
            {
                using (var k = Process.Start(new ProcessStartInfo("taskkill.exe", "/T /F /PID " + pid) { UseShellExecute = false, CreateNoWindow = true }))
                    k.WaitForExit(3000);
            }
            catch { }
            Adicionar("^C", 1);
        }

        public void Limpar() { lock (trava) { Base += Linhas.Count; Linhas.Clear(); } Avisar(); }

        public List<Linha> Copia(out int base_) { lock (trava) { base_ = Base; return new List<Linha>(Linhas); } }

        public List<string> TirarParaHistorico() { lock (trava) { var l = new List<string>(ParaHistorico); ParaHistorico.Clear(); return l; } }

        // texto entre duas posições (linha absoluta, coluna), do jeito que o terminal faz: a primeira
        // linha a partir da coluna, a última até a coluna, as do meio inteiras; pedaços de uma linha
        // quebrada voltam emendados, sem a quebra
        public string Texto(int l0, int c0, int l1, int c1)
        {
            var sb = new StringBuilder();
            lock (trava)
            {
                for (int a = Math.Max(l0, Base); a <= l1 && a - Base < Linhas.Count; a++)
                {
                    var l = Linhas[a - Base];
                    int de = a == l0 ? Math.Max(0, Math.Min(c0, l.Texto.Length)) : 0;
                    int ate = a == l1 ? Math.Max(de, Math.Min(c1, l.Texto.Length)) : l.Texto.Length;
                    if (a > l0 && !l.Continua) sb.Append("\r\n");
                    sb.Append(l.Texto, de, ate - de);
                }
            }
            return sb.ToString();
        }

        // texto das linhas [de, ate] (índices absolutos), com as linhas quebradas emendadas de volta
        public string Texto(int de, int ate)
        {
            var sb = new StringBuilder();
            lock (trava)
            {
                for (int a = Math.Max(de, Base); a <= ate && a - Base < Linhas.Count; a++)
                {
                    var l = Linhas[a - Base];
                    if (sb.Length > 0 && !l.Continua) sb.Append("\r\n");
                    sb.Append(l.Texto);
                }
            }
            return sb.ToString();
        }

        public void Simular(string pasta, params string[] linhas)
        {
            Pasta = pasta;
            foreach (var l in linhas) Adicionar(l.StartsWith("> ") ? l.Substring(2) : l.StartsWith("! ") ? l.Substring(2) : l,
                l.StartsWith("> ") ? 2 : l.StartsWith("! ") ? 1 : 0);
        }

        void Adicionar(string t, int tipo)
        {
            t = (t ?? "").Replace("\t", "    ").TrimEnd();
            lock (trava)
            {
                // sem linha em branco logo depois do comando nem duas seguidas (as tabelas vêm cheias delas)
                if (t.Length == 0 && (Linhas.Count == 0 || Linhas[Linhas.Count - 1].Tipo == 2 || Linhas[Linhas.Count - 1].Texto.Length == 0)) return;
                // quebra o que passar da largura (programas que não respeitam a largura pedida)
                int col = Math.Max(20, Colunas);
                bool continua = false;
                do
                {
                    Linhas.Add(new Linha { Texto = t.Length > col ? t.Substring(0, col) : t, Tipo = tipo, Continua = continua });
                    t = t.Length > col ? t.Substring(col) : "";
                    continua = true;
                } while (t.Length > 0);
                if (Linhas.Count > MaxLinhas) { int sai = Linhas.Count - MaxLinhas; Linhas.RemoveRange(0, sai); Base += sai; }
            }
            Avisar();
        }

        void Avisar() { var m = Mudou; if (m != null) m(); }
    }
}
