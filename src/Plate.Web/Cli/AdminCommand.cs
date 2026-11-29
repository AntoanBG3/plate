using System.Globalization;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Plate.Web.Features.Food;

namespace Plate.Web.Cli;

/// <summary>
/// <c>dotnet Plate.Web.dll admin audit [--since 30d] [--json]</c> and <c>admin refresh-barcode &lt;code&gt;</c> (SPEC 12).
/// </summary>
public static class AdminCommand
{
    public const string Name = "admin";

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter? output = null)
    {
        var o = output ?? Console.Out;
        var rest = args.Skip(1).ToArray();
        if (rest is ["refresh-barcode", var code])
        {
            return await RefreshBarcodeAsync(services, code, o);
        }

        if (rest is not ["audit", ..])
        {
            Console.Error.WriteLine("Usage: admin audit [--since 30d|<date>] [--json] | admin refresh-barcode <code>");
            return 2;
        }

        DateTimeOffset since;
        try
        {
            since = Features.Feedback.TimeWindow.Since(CliArgs.Option(rest, "--since"), TimeSpan.FromDays(30), DateTimeOffset.UtcNow)!.Value;
        }
        catch (FormatException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }

        using var scope = services.CreateScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AdminAuditLog>().RecentAsync(since, 500, CancellationToken.None);
        if (rest.Contains("--json"))
        {
            FeedbackCommand.WriteJson(o, entries);
            return 0;
        }

        foreach (var e in entries)
        {
            o.WriteLine(string.Join("  ", new[]
            {
                e.At.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "Z",
                e.Via.ToString().ToLowerInvariant(),
                e.Action,
                e.Target,
                e.Detail,
                e.Ip,
            }.Where(s => !string.IsNullOrEmpty(s))));
        }

        o.WriteLine($"{entries.Count} entries.");
        return 0;
    }

    private static async Task<int> RefreshBarcodeAsync(IServiceProvider services, string code, TextWriter o)
    {
        using var scope = services.CreateScope();
        var foods = scope.ServiceProvider.GetRequiredService<FoodItemService>();
        var audit = scope.ServiceProvider.GetRequiredService<AdminAuditLog>();
        BarcodeRefreshResult result;
        try
        {
            result = await foods.RefreshOpenFoodFactsAsync(code, CancellationToken.None);
        }
        catch (ValidationException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }

        if (!result.Updated || result.Item is not { } item)
        {
            Console.Error.WriteLine($"Open Food Facts returned {result.Status} for {code}.");
            return 1;
        }

        var before = string.IsNullOrEmpty(result.OldName) ? "(new)" : $"{result.OldName}{(result.OldNameBg is null ? "" : $" / {result.OldNameBg}")}";
        var after = $"{item.Name}{(item.NameBg is null ? "" : $" / {item.NameBg}")}";
        await audit.WriteAsync(AuditActions.BarcodeRefresh, item.Barcode ?? code, $"{before} -> {after}", CancellationToken.None);
        o.WriteLine($"Refreshed #{item.Id} ({item.Barcode}): {before} -> {after}");
        return 0;
    }
}
