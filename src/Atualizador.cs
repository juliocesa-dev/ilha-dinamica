using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;

namespace IlhaDinamica
{
    // "Procurar atualização" do menu. Só roda quando a pessoa pede: nada fica checando em segundo plano.
    // 1. pergunta à API do GitHub qual é a última versão (só o campo "tag_name" do JSON). O
    //    redirecionamento de ".../releases/latest" não serve: para o .NET ele seguiu apontando a
    //    versão anterior por bastante tempo depois de uma release nova;
    // 2. se for mais nova, baixa o exe dessa versão para a pasta temporária;
    // 3. confere se o arquivo é um exe da versão esperada e roda com --silencioso --atualizada.
    //    O instalador fecha esta ilha, troca o exe e abre a nova, que avisa "atualizada".
    static class Atualizador
    {
        const string Repo = "https://github.com/juliocesa-dev/ilha-dinamica";
        const string Api = "https://api.github.com/repos/juliocesa-dev/ilha-dinamica/releases/latest";

        public sealed class Resultado
        {
            public Version Nova;    // null = já está na mais nova
            public string Tag, Erro;
        }

        public static void Procurar(Action<Resultado> fim)
        {
            new Thread(() =>
            {
                var r = new Resultado();
                try
                {
                    Seguranca();
                    var req = (HttpWebRequest)WebRequest.Create(Api);
                    req.UserAgent = "IlhaDinamica/" + Program.Versao;
                    req.Accept = "application/vnd.github+json";
                    req.Timeout = 15000;
                    string json;
                    using (var resp = req.GetResponse())
                    using (var sr = new StreamReader(resp.GetResponseStream())) json = sr.ReadToEnd();
                    var m = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"");
                    if (!m.Success) throw new Exception(L.T("o GitHub não respondeu com uma versão", "GitHub did not return a version"));
                    r.Tag = m.Groups[1].Value;
                    Version v;
                    if (!Version.TryParse(r.Tag.TrimStart('v', 'V'), out v)) throw new Exception(L.T("versão inválida: ", "invalid version: ") + r.Tag);
                    if (v > Atual) r.Nova = v;
                }
                catch (Exception e) { r.Erro = Mensagem(e); }
                fim(r);
            }) { IsBackground = true, Name = "atualizacao" }.Start();
        }

        public static void Baixar(Resultado r, Action<string> erro)
        {
            new Thread(() =>
            {
                try
                {
                    Seguranca();
                    string pasta = Path.Combine(Path.GetTempPath(), "IlhaDinamica-atualizacao");
                    Directory.CreateDirectory(pasta);
                    string exe = Path.Combine(pasta, "IlhaDinamica.exe");
                    using (var wc = new WebClient())
                    {
                        wc.Headers[HttpRequestHeader.UserAgent] = "IlhaDinamica/" + Program.Versao;
                        wc.DownloadFile(Repo + "/releases/download/" + Uri.EscapeDataString(r.Tag) + "/IlhaDinamica.exe", exe);
                    }
                    // não roda nada que não seja o exe da versão anunciada
                    var info = FileVersionInfo.GetVersionInfo(exe);
                    Version baixada;
                    if (!Version.TryParse(info.FileVersion ?? "", out baixada) || baixada.Major != r.Nova.Major ||
                        baixada.Minor != r.Nova.Minor || baixada.Build != Math.Max(0, r.Nova.Build) ||
                        !string.Equals(info.ProductName, Program.NomeBonito, StringComparison.Ordinal))
                    {
                        try { File.Delete(exe); } catch { }
                        throw new Exception(L.T("o arquivo baixado não é a versão ", "the downloaded file is not version ") + r.Tag);
                    }
                    Process.Start(new ProcessStartInfo(exe, "--silencioso --atualizada") { UseShellExecute = false });
                }
                catch (Exception e) { erro(Mensagem(e)); }
            }) { IsBackground = true, Name = "atualizacao" }.Start();
        }

        public static Version Atual { get { return Version.Parse(Program.Versao); } }

        static void Seguranca()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        static string Mensagem(Exception e)
        {
            var w = e as WebException;
            if (w != null && w.Status != WebExceptionStatus.ProtocolError) return L.T("sem conexão com o GitHub", "can't reach GitHub");
            var http = w == null ? null : w.Response as HttpWebResponse;
            if (http != null && (int)http.StatusCode == 403) return L.T("o GitHub limitou as consultas, tente daqui a pouco", "GitHub is limiting requests, try again soon");
            return e.Message;
        }
    }
}
