using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace zTrans
{
    // Minimal OpenAI-compatible /chat/completions client with SSE streaming.
    // One instance per request; callbacks run on a background thread.
    internal sealed class LlmClient
    {
        private readonly AppConfig cfg;
        private readonly string apiKey;
        private volatile HttpWebRequest request;
        private volatile bool cancelled;
        private volatile bool hitTokenLimit;

        public bool HitTokenLimit { get { return hitTokenLimit; } }

        public LlmClient(AppConfig cfg, string apiKey)
        {
            this.cfg = cfg;
            this.apiKey = apiKey;
        }

        public void Cancel()
        {
            cancelled = true;
            HttpWebRequest r = request;
            if (r != null)
            {
                try { r.Abort(); } catch (Exception) { }
            }
        }

        // Starts the request on a background thread. onDelta receives text chunks as they
        // arrive; onDone receives null on success or a user-facing error message.
        // userContent is a plain string, or an OpenAI-style content array (see VisionContent).
        public void StartStream(string systemPrompt, object userContent, Action<string> onDelta, Action<string> onDone)
        {
            Thread t = new Thread(delegate ()
            {
                string error = null;
                try
                {
                    Run(systemPrompt, userContent, onDelta);
                }
                catch (Exception ex)
                {
                    error = cancelled ? null : Describe(ex);
                }
                if (!cancelled) onDone(error);
            });
            t.IsBackground = true;
            t.Start();
        }

        private void Run(string systemPrompt, object userContent, Action<string> onDelta)
        {
            if (string.IsNullOrEmpty(apiKey)) throw new LlmException("尚未设置 API Key，请在托盘菜单“设置”中填写。");

            JavaScriptSerializer json = new JavaScriptSerializer();
            json.MaxJsonLength = int.MaxValue;
            byte[] body = Encoding.UTF8.GetBytes(json.Serialize(BuildBody(json, systemPrompt, userContent)));

            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(cfg.ChatEndpoint());
            req.Method = "POST";
            req.ContentType = "application/json";
            req.Accept = "text/event-stream";
            req.Headers["Authorization"] = "Bearer " + apiKey;
            req.UserAgent = "zTrans/1.0";
            req.Timeout = cfg.TimeoutSeconds * 1000;
            req.ReadWriteTimeout = cfg.TimeoutSeconds * 1000;
            req.ServicePoint.Expect100Continue = false;
            req.Proxy = BuildProxy(cfg);
            request = req;
            if (cancelled) return;

            using (Stream rs = req.GetRequestStream()) rs.Write(body, 0, body.Length);

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                bool gotContent = false;
                string line;
                while (!cancelled && (line = reader.ReadLine()) != null)
                {
                    if (!line.StartsWith("data:")) continue;
                    string data = line.Substring(5).Trim();
                    if (data == "[DONE]") break;
                    if (data.Length == 0) continue;
                    bool truncated;
                    string delta = ExtractDelta(json, data, out truncated);
                    if (truncated) hitTokenLimit = true;
                    if (!string.IsNullOrEmpty(delta))
                    {
                        gotContent = true;
                        onDelta(delta);
                    }
                }
                if (!gotContent && !cancelled) throw new LlmException("接口没有返回内容，请检查模型名称是否正确。");
            }
        }

        private Dictionary<string, object> BuildBody(JavaScriptSerializer json, string systemPrompt, object userContent)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["model"] = cfg.Model;
            body["messages"] = new object[]
            {
                new Dictionary<string, object> { { "role", "system" }, { "content", systemPrompt } },
                new Dictionary<string, object> { { "role", "user" }, { "content", userContent } }
            };
            body["stream"] = true;
            body["temperature"] = cfg.Temperature;
            body["max_tokens"] = cfg.MaxTokens;

            if (!string.IsNullOrWhiteSpace(cfg.ExtraBody))
            {
                Dictionary<string, object> extra;
                try
                {
                    extra = json.DeserializeObject(cfg.ExtraBody) as Dictionary<string, object>;
                }
                catch (Exception)
                {
                    throw new LlmException("“额外请求参数”不是合法的 JSON，请在设置中修改或清空。");
                }
                if (extra != null)
                {
                    foreach (KeyValuePair<string, object> kv in extra) body[kv.Key] = kv.Value;
                }
            }
            return body;
        }

        // Pulls choices[0].delta.content out of one SSE chunk. Reasoning tokens are ignored.
        private static string ExtractDelta(JavaScriptSerializer json, string data, out bool hitLength)
        {
            hitLength = false;
            Dictionary<string, object> obj = json.DeserializeObject(data) as Dictionary<string, object>;
            if (obj == null) return null;
            object errObj;
            if (obj.TryGetValue("error", out errObj)) throw new LlmException("接口返回错误：" + ErrorMessage(errObj));
            object choicesObj;
            if (!obj.TryGetValue("choices", out choicesObj)) return null;
            object[] choices = choicesObj as object[];
            if (choices == null || choices.Length == 0) return null;
            Dictionary<string, object> choice = choices[0] as Dictionary<string, object>;
            if (choice == null) return null;
            object finishObj;
            if (choice.TryGetValue("finish_reason", out finishObj) && "length".Equals(finishObj as string, StringComparison.OrdinalIgnoreCase))
                hitLength = true;
            object deltaObj;
            if (!choice.TryGetValue("delta", out deltaObj)) return null;
            Dictionary<string, object> delta = deltaObj as Dictionary<string, object>;
            if (delta == null) return null;
            object content;
            if (delta.TryGetValue("content", out content)) return content as string;
            return null;
        }

        private static string ErrorMessage(object errObj)
        {
            Dictionary<string, object> err = errObj as Dictionary<string, object>;
            if (err != null)
            {
                object msg;
                if (err.TryGetValue("message", out msg) && msg != null) return msg.ToString();
            }
            return errObj == null ? "" : errObj.ToString();
        }

        public static IWebProxy BuildProxy(AppConfig cfg)
        {
            switch (cfg.Proxy)
            {
                case ProxyMode.System:
                    return WebRequest.GetSystemWebProxy();
                case ProxyMode.Custom:
                    try { return new WebProxy(cfg.ProxyAddress); }
                    catch (Exception) { throw new LlmException("代理地址格式不正确：" + cfg.ProxyAddress); }
                default:
                    return null; // direct connection
            }
        }

        private static string Describe(Exception ex)
        {
            if (ex is LlmException) return ex.Message;
            WebException we = ex as WebException;
            if (we != null)
            {
                HttpWebResponse resp = we.Response as HttpWebResponse;
                if (resp != null)
                {
                    int code = (int)resp.StatusCode;
                    string detail = ReadErrorBody(resp);
                    string hint;
                    switch (code)
                    {
                        case 400: hint = "请求参数有误（可检查模型名称或“额外请求参数”）"; break;
                        case 401: hint = "API Key 无效"; break;
                        case 402: hint = "账户余额不足"; break;
                        case 403: hint = "没有访问权限"; break;
                        case 404: hint = "接口地址或模型名称不存在"; break;
                        case 429: hint = "请求太频繁或额度用完"; break;
                        default: hint = code >= 500 ? "服务端暂时故障，请稍后重试" : "请求失败"; break;
                    }
                    return "HTTP " + code + "：" + hint + (detail.Length > 0 ? "\n" + detail : "");
                }
                switch (we.Status)
                {
                    case WebExceptionStatus.Timeout: return "请求超时，请检查网络或代理设置。";
                    case WebExceptionStatus.NameResolutionFailure: return "无法解析接口域名，请检查网络。";
                    case WebExceptionStatus.ProxyNameResolutionFailure: return "无法连接代理服务器。";
                    case WebExceptionStatus.ConnectFailure: return "无法连接到接口服务器，请检查网络或代理设置。";
                    case WebExceptionStatus.TrustFailure:
                    case WebExceptionStatus.SecureChannelFailure: return "HTTPS 连接失败（证书或 TLS 问题）。";
                }
                return "网络错误：" + we.Message;
            }
            if (ex is IOException) return "网络连接中断：" + ex.Message;
            return "出错了：" + ex.Message;
        }

        private static string ReadErrorBody(HttpWebResponse resp)
        {
            try
            {
                using (StreamReader r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string text = r.ReadToEnd();
                    try
                    {
                        Dictionary<string, object> obj = new JavaScriptSerializer().DeserializeObject(text) as Dictionary<string, object>;
                        object err;
                        if (obj != null && obj.TryGetValue("error", out err)) text = ErrorMessage(err);
                    }
                    catch (Exception) { }
                    return text.Length > 300 ? text.Substring(0, 300) : text;
                }
            }
            catch (Exception)
            {
                return "";
            }
        }
    }

    internal sealed class LlmException : Exception
    {
        public LlmException(string message) : base(message) { }
    }

    // Helpers for sending a screenshot to an OpenAI-compatible vision model.
    internal static class Vision
    {
        public const int MaxSide = 2048;

        // [{type:text}, {type:image_url, image_url:{url:data:image/png;base64,...}}]
        public static object[] Content(string text, System.Drawing.Bitmap image)
        {
            return new object[]
            {
                new Dictionary<string, object> { { "type", "text" }, { "text", text } },
                new Dictionary<string, object>
                {
                    { "type", "image_url" },
                    { "image_url", new Dictionary<string, object> { { "url", DataUrl(image) } } }
                }
            };
        }

        // PNG keeps text edges sharp; very large captures are scaled down to MaxSide.
        public static string DataUrl(System.Drawing.Bitmap image)
        {
            System.Drawing.Bitmap b = image;
            int side = Math.Max(image.Width, image.Height);
            if (side > MaxSide)
            {
                double f = (double)MaxSide / side;
                b = new System.Drawing.Bitmap(Math.Max(1, (int)(image.Width * f)), Math.Max(1, (int)(image.Height * f)));
                using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(b))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(image, 0, 0, b.Width, b.Height);
                }
            }
            try
            {
                using (MemoryStream ms = new MemoryStream())
                {
                    b.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
                }
            }
            finally
            {
                if (!ReferenceEquals(b, image)) b.Dispose();
            }
        }

        // Heuristic for "this model/endpoint does not accept images": a 4xx request error whose
        // message talks about images, vision or an unknown content variant (DeepSeek's old
        // text-only API answered "unknown variant `image_url`").
        public static bool LooksLikeImageUnsupported(string error)
        {
            if (string.IsNullOrEmpty(error)) return false;
            if (!(error.StartsWith("HTTP 400") || error.StartsWith("HTTP 415") || error.StartsWith("HTTP 422") || error.StartsWith("接口返回错误"))) return false;
            string e = error.ToLowerInvariant();
            return e.Contains("image") || e.Contains("vision") || e.Contains("multimodal") || e.Contains("multi-modal") ||
                   e.Contains("variant") || e.Contains("图片") || e.Contains("图像");
        }
    }
}
