using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetDaemon.HassModel.Notifications;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace NetDaemon.HassModel.CodeGenerator.CodeGeneration;

internal static class NotificationTargetsGenerator
{
    private const string MobileAppPrefix = "mobile_app_";

    private static readonly HashSet<string> ExcludedNotifyServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "persistent_notification",
        "send_message"
    };

    private static readonly HashSet<string> ReservedMemberNames = new(StringComparer.Ordinal)
    {
        "MobileApps",
        "Equals",
        "GetHashCode",
        "ToString",
        "GetType",
        NotificationTargetsClassName
    };

    public static MemberDeclarationSyntax Generate(IReadOnlyCollection<HassServiceDomain> serviceDomains)
    {
        var notifyServices = serviceDomains
            .Where(d => string.Equals(d.Domain, "notify", StringComparison.OrdinalIgnoreCase))
            .SelectMany(d => d.Services)
            .Where(s => !string.IsNullOrWhiteSpace(s.Service) && !ExcludedNotifyServices.Contains(s.Service))
            .DistinctBy(s => s.Service, StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s.Service, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        // Reserve non-mobile-app names first so mobile_app_<name> does not collide with an existing notify.<name> group.
        var usedNames = new HashSet<string>(ReservedMemberNames, StringComparer.Ordinal);
        var entries = new List<(string PropertyName, string ServiceName, string DisplayName, bool IsMobileApp)>(notifyServices.Length);

        var nonMobileApps = notifyServices.Where(s => !IsMobileAppService(s.Service)).ToArray();
        var mobileApps = notifyServices.Where(s => IsMobileAppService(s.Service)).ToArray();

        foreach (var service in nonMobileApps)
        {
            var propertyName = AllocateUniqueName(service.Service.ToValidCSharpPascalCase(), usedNames);
            var displayName = FormatDisplayName(service.Service);
            entries.Add((propertyName, service.Service, displayName, false));
        }

        foreach (var service in mobileApps)
        {
            var stripped = service.Service[MobileAppPrefix.Length..];
            var preferredName = string.IsNullOrWhiteSpace(stripped)
                ? service.Service.ToValidCSharpPascalCase()
                : stripped.ToValidCSharpPascalCase();

            var candidateName = usedNames.Contains(preferredName)
                ? service.Service.ToValidCSharpPascalCase()
                : preferredName;

            var propertyName = AllocateUniqueName(candidateName, usedNames);
            var displayName = FormatDisplayName(string.IsNullOrWhiteSpace(stripped) ? service.Service : stripped);
            entries.Add((propertyName, service.Service, displayName, true));
        }

        entries.Sort((a, b) => string.Compare(a.PropertyName, b.PropertyName, StringComparison.Ordinal));

        var members = new List<MemberDeclarationSyntax>(entries.Count + 1);
        foreach (var entry in entries)
        {
            var serviceLiteral = LiteralExpression(SyntaxKind.StringLiteralExpression, Literal(entry.ServiceName)).ToFullString();
            var displayLiteral = LiteralExpression(SyntaxKind.StringLiteralExpression, Literal(entry.DisplayName)).ToFullString();

            members.Add(
                PropertyWithExpressionBodyNew(
                        entry.IsMobileApp ? nameof(MobileAppTarget) : nameof(NotificationTarget),
                        entry.PropertyName,
                        "_haContext",
                        serviceLiteral,
                        displayLiteral)
                    .WithSummaryComment($"Home Assistant service: notify.{entry.ServiceName}"));
        }

        var mobileAppPropertyNames = entries
            .Where(e => e.IsMobileApp)
            .Select(e => e.PropertyName)
            .ToArray();

        var mobileAppsExpression = mobileAppPropertyNames.Length == 0
            ? "[]"
            : $"[{string.Join(", ", mobileAppPropertyNames)}]";

        var mobileAppsProperty = ParseMemberDeclaration(
                $"public IReadOnlyList<{nameof(MobileAppTarget)}> MobileApps => {mobileAppsExpression};")!
            .WithSummaryComment("All discovered Mobile App notification targets (notify.mobile_app_*).");

        members.Add(mobileAppsProperty);

        return ClassWithInjectedHaContext(NotificationTargetsClassName)
            .WithModifiers(TokenList(
                Token(SyntaxKind.PublicKeyword),
                Token(SyntaxKind.SealedKeyword),
                Token(SyntaxKind.PartialKeyword)))
            .AddMembers(members.ToArray());
    }

    private static bool IsMobileAppService(string serviceName) =>
        serviceName.StartsWith(MobileAppPrefix, StringComparison.OrdinalIgnoreCase);

    private static string AllocateUniqueName(string baseName, HashSet<string> usedNames)
    {
        if (usedNames.Add(baseName))
        {
            return baseName;
        }

        var suffix = 2;
        while (!usedNames.Add($"{baseName}{suffix}"))
        {
            suffix++;
        }

        return $"{baseName}{suffix}";
    }

    private static string FormatDisplayName(string slug)
    {
        var words = slug.Split('_', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0)
        {
            return slug;
        }

        return string.Join(' ', words.Select(static word =>
            word.Length == 1
                ? word.ToUpper(CultureInfo.InvariantCulture)
                : char.ToUpper(word[0], CultureInfo.InvariantCulture) + word[1..]));
    }
}
