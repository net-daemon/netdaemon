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

    private readonly record struct TargetEntry(string PropertyName, string ServiceName, string DisplayName, bool IsMobileApp);

    public static MemberDeclarationSyntax Generate(IReadOnlyCollection<HassServiceDomain> serviceDomains)
    {
        var serviceNames = GetNotifyServiceNames(serviceDomains);

        // The spreads are evaluated in order, so non-mobile-app services claim their names first and
        // mobile_app_<name> does not collide with an existing notify.<name> group.
        var usedNames = new HashSet<string>(ReservedMemberNames, StringComparer.Ordinal);
        TargetEntry[] entries =
        [
            .. serviceNames.Where(s => !IsMobileAppService(s)).Select(s => CreateServiceEntry(s, usedNames)),
            .. serviceNames.Where(IsMobileAppService).Select(s => CreateMobileAppEntry(s, usedNames))
        ];

        var sortedEntries = entries.OrderBy(e => e.PropertyName, StringComparer.Ordinal).ToArray();

        return ClassWithInjectedHaContext(NotificationTargetsClassName)
            .WithModifiers(TokenList(
                Token(SyntaxKind.PublicKeyword),
                Token(SyntaxKind.SealedKeyword),
                Token(SyntaxKind.PartialKeyword)))
            .AddMembers([.. sortedEntries.Select(GenerateTargetProperty), GenerateMobileAppsProperty(sortedEntries)]);
    }

    private static string[] GetNotifyServiceNames(IEnumerable<HassServiceDomain> serviceDomains) =>
        serviceDomains
            .Where(d => string.Equals(d.Domain, "notify", StringComparison.OrdinalIgnoreCase))
            .SelectMany(d => d.Services)
            .Select(s => s.Service)
            .Where(s => !string.IsNullOrWhiteSpace(s) && !ExcludedNotifyServices.Contains(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    // notify.family_phones becomes FamilyPhones
    private static TargetEntry CreateServiceEntry(string serviceName, HashSet<string> usedNames) =>
        new(AllocateUniqueName(serviceName.ToValidCSharpPascalCase(), usedNames), serviceName, FormatDisplayName(serviceName), IsMobileApp: false);

    // notify.mobile_app_tomas_iphone becomes TomasIphone, or MobileAppTomasIphone when TomasIphone is already taken
    private static TargetEntry CreateMobileAppEntry(string serviceName, HashSet<string> usedNames)
    {
        var deviceName = serviceName[MobileAppPrefix.Length..];
        var shortName = string.IsNullOrWhiteSpace(deviceName) ? serviceName : deviceName;

        var preferredName = shortName.ToValidCSharpPascalCase();
        var candidateName = usedNames.Contains(preferredName) ? serviceName.ToValidCSharpPascalCase() : preferredName;

        return new(AllocateUniqueName(candidateName, usedNames), serviceName, FormatDisplayName(shortName), IsMobileApp: true);
    }

    private static MemberDeclarationSyntax GenerateTargetProperty(TargetEntry entry) =>
        PropertyWithExpressionBodyNew(
                entry.IsMobileApp ? nameof(MobileAppTarget) : nameof(NotificationTarget),
                entry.PropertyName,
                "_haContext",
                StringLiteral(entry.ServiceName),
                StringLiteral(entry.DisplayName))
            .WithSummaryComment($"Home Assistant service: notify.{entry.ServiceName}");

    private static MemberDeclarationSyntax GenerateMobileAppsProperty(IEnumerable<TargetEntry> entries)
    {
        var propertyNames = entries.Where(e => e.IsMobileApp).Select(e => e.PropertyName);

        return ParseMemberDeclaration(
                $"public IReadOnlyList<{nameof(MobileAppTarget)}> MobileApps => [{string.Join(", ", propertyNames)}];")!
            .WithSummaryComment("All discovered Mobile App notification targets (notify.mobile_app_*).");
    }

    private static string StringLiteral(string value) =>
        LiteralExpression(SyntaxKind.StringLiteralExpression, Literal(value)).ToFullString();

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
