using System.Security.Cryptography;
using Microsoft.Playwright;

namespace AdminKit.PackageTests;

/// <summary>Browser steps that the packed-host tests share: the first sign-in and the style check.</summary>
internal static class PackagedBrowser
{
    internal const string Password = "correct horse battery staple";

    // The first sign-in enrolls the authenticator: the page shows the key, and the code of that key confirms it.
    // Returns the time step that the sign-in used and the key, so a later proof can wait for a new step.
    internal static async Task<(long Step, string Key)> SignInAsync(IPage page, string origin)
    {
        await page.GotoAsync(origin + "/admin/login");
        await page.FillAsync("#adminkit-email", "owner@example.com");
        await page.FillAsync("#adminkit-password", Password);
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync("**/admin/login/enroll**");
        var key = (await page.Locator(".adminkit-totp-key").InnerTextAsync()).Replace(" ", string.Empty, StringComparison.Ordinal);
        var step = CurrentStep();
        await page.FillAsync("#adminkit-code", TotpCode(key, step));
        await page.ClickAsync("button[type=submit]");
        await page.Locator("a[href='/admin/']").First.WaitForAsync();
        return (step, key);
    }

    /// <summary>
    /// A code of a time step after <paramref name="usedStep"/> on the real clock: it waits for the next 30-second step
    /// when needed, because a step is accepted once (the sign-in used it).
    /// </summary>
    internal static async Task<string> NextCodeAsync(string key, long usedStep)
    {
        while (CurrentStep() <= usedStep)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500));
        }

        return TotpCode(key, CurrentStep());
    }

    private static long CurrentStep() => DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;

    // RFC 6238: HMAC-SHA1, 6 digits, 30-second steps. The key is the Base32 text of the enrollment page.
    private static string TotpCode(string base32, long step)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        var buffer = 0;
        var bits = 0;
        foreach (var c in base32.TrimEnd('='))
        {
            buffer = (buffer << 5) | alphabet.IndexOf(char.ToUpperInvariant(c), StringComparison.Ordinal);
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }

        var counter = new byte[8];
        for (var i = 7; i >= 0; i--)
        {
            counter[i] = (byte)(step & 0xFF);
            step >>= 8;
        }

        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA1, bytes.ToArray());
        hmac.AppendData(counter);
        var hash = hmac.GetHashAndReset();
        var offset = hash[^1] & 0x0F;
        var value = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (value % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static async Task<List<string>> StyleProblemsAsync(IPage page, string state, string? extraScript = null)
    {
        var found = new List<string>();
        foreach (var width in new[] { 360, 1280 })
        {
            await page.SetViewportSizeAsync(width, 800);
            await page.WaitForTimeoutAsync(500);
            found.AddRange((await page.EvaluateAsync<string[]>(StyleProblems)).Select(p => $"{state} {width}px: {p}"));
            if (extraScript is not null)
            {
                found.AddRange((await page.EvaluateAsync<string[]>(extraScript)).Select(p => $"{state} {width}px: {p}"));
            }
        }

        return found;
    }

    private const string StyleProblems = """
        () => {
          const problems = [];
          const transparent = c => c === 'transparent' || /rgba\(.*,\s*0\)$/.test(c);
          const sheets = [...document.styleSheets].map(s => (s.href || '').split('?')[0]);
          if (!sheets.some(h => /\/adminkit(\.\w+)?\.css$/.test(h))) problems.push('adminkit.css is not loaded');
          if (!sheets.some(h => /\/MudBlazor\.min(\.\w+)?\.css$/.test(h))) problems.push('MudBlazor.min.css is not loaded');
          const visible = el => { const r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0 && getComputedStyle(el).visibility === 'visible'; };
          const background = el => { let e = el; while (e) { const c = getComputedStyle(e).backgroundColor; if (!transparent(c)) return c; e = e.parentElement; } return 'rgb(255, 255, 255)'; };
          const buttons = [...document.querySelectorAll('.adminkit-page .mud-button-root:not(.mud-icon-button)')].filter(visible);
          for (const button of buttons) {
            const s = getComputedStyle(button);
            const border = parseFloat(s.borderTopWidth) >= 1 && s.borderTopStyle !== 'none' && !transparent(s.borderTopColor) && s.borderTopColor !== background(button.parentElement);
            const fill = !transparent(s.backgroundColor) && s.backgroundColor !== background(button.parentElement);
            const text = s.color !== background(button.parentElement);
            if (!border && !fill && !text) problems.push('button "' + button.textContent.trim() + '": no border, background or contrast');
          }
          const zone = document.querySelector('.adminkit-dropzone');
          if (zone) {
            const z = getComputedStyle(zone);
            if (parseFloat(z.borderTopWidth) < 1 || z.borderTopStyle === 'none') problems.push('the drop zone has no border');
            const input = zone.querySelector('input[type=file]');
            if (!input || input.getBoundingClientRect().width < zone.clientWidth - 1 || input.getBoundingClientRect().height < zone.clientHeight - 1) problems.push('the file input does not cover the drop zone');
          }
          const overflow = document.documentElement.scrollWidth - document.documentElement.clientWidth;
          if (overflow > 0) {
            const wide = [...document.body.querySelectorAll('*')].filter(e => e.getBoundingClientRect().right > document.documentElement.clientWidth + 1).pop();
            problems.push('horizontal overflow of ' + overflow + ' px (' + (wide ? wide.tagName.toLowerCase() + '.' + [...wide.classList].join('.') : '?') + ')');
          }
          return problems;
        }
        """;
}
