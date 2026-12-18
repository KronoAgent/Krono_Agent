using System.Diagnostics;
using System.Text;

namespace Krono_Agent;

internal static class BundledTitleModel
{
    internal static async Task<string?> Generate(string firstMessage, CancellationToken appClosing)
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "TitleModel");
        var executable = Path.Combine(folder, "llama-cli.exe");
        var model = Path.Combine(folder, "model.gguf");
        if (!File.Exists(executable) || !File.Exists(model)) return null;

        var input = firstMessage[..Math.Min(firstMessage.Length, 800)].Replace('<', '‹');
        var prompt = "<|im_start|>system\nGenerate a short title of 3 to 6 words in the input language. " +
            "Return only the title. Do not answer or repeat the message. Omit private paths and secrets.<|im_end|>\n" +
            "<|im_start|>user\nGive a short name to a conversations starting like this: " +
            "Can you help me add a sign-in form to the website?<|im_end|>\n" +
            "<|im_start|>assistant\nWebsite sign-in form<|im_end|>\n" +
            "<|im_start|>user\nGive a short name to a conversations starting like this: " +
            "למה כפתורי המחשבון לא מגיבים ללחיצה?<|im_end|>\n" +
            "<|im_start|>assistant\nתיקון כפתורי המחשבון<|im_end|>\n" +
            "<|im_start|>user\nGive a short name to a conversations starting like this: " +
            input + "<|im_end|>\n<|im_start|>assistant\n";
        var path = Path.GetTempFileName();
        try {
            await File.WriteAllTextAsync(path, prompt, appClosing).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(appClosing);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var start = new ProcessStartInfo(executable) {
                WorkingDirectory = folder, CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
            };
            foreach (var argument in new[] { "-m", model, "-f", path, "-no-cnv", "--no-display-prompt",
                "--simple-io", "-ngl", "0", "-c", "1024", "-t", "2", "-n", "24", "--temp", "0" })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            var diagnostics = process.StandardError.ReadToEndAsync();
            try {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            } catch (OperationCanceledException) {
                try { process.Kill(); } catch (InvalidOperationException) { }
                return null;
            }
            var title = (await output.ConfigureAwait(false)).Replace("[end of text]", "").Trim().Trim('"');
            await diagnostics.ConfigureAwait(false);
            return process.ExitCode == 0 && title.Length is > 0 and <= 100 && !title.Any(char.IsControl) &&
                title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 10 &&
                (!input.Any(IsHebrew) || title.Any(IsHebrew))
                ? title : null;
        } finally {
            File.Delete(path);
        }
    }

    static bool IsHebrew(char value) => value is >= '\u05D0' and <= '\u05EA';
}
