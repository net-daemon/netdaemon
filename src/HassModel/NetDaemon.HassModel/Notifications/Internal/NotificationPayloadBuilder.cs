namespace NetDaemon.HassModel.Notifications.Internal;

internal sealed record BuiltActionablePayload<TAction>(
    string Tag,
    Dictionary<string, object?> Data,
    Dictionary<string, TAction> ActionMap,
    bool HasSingleTextInput,
    TAction? SingleTextInputKey);

internal static class NotificationPayloadBuilder
{
    public const string ClearNotificationMessage = "clear_notification";
    public const string ReplyActionId = "REPLY";
    public const string UriActionId = "URI";
    public const string CorrelationIdField = "nd_correlation_id";

    public static Dictionary<string, object?> BuildLegacyServicePayload(string message, string? title, object? data)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["message"] = message
        };

        if (!string.IsNullOrEmpty(title))
        {
            payload["title"] = title;
        }

        if (data is not null)
        {
            payload["data"] = data;
        }

        return payload;
    }

    public static Dictionary<string, object?> BuildEntityServicePayload(string message, string? title, object? data)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["message"] = message
        };

        if (!string.IsNullOrEmpty(title))
        {
            payload["title"] = title;
        }

        // Only attach nested `data` when present so simple Send() works across all HA notify.* entities.
        if (data is not null)
        {
            payload["data"] = data;
        }

        return payload;
    }

    public static Dictionary<string, object?>? BuildSimpleData(NotificationOptions? options)
    {
        if (options is null)
        {
            return null;
        }

        var data = new Dictionary<string, object?>(StringComparer.Ordinal);
        ApplyOptions(data, options, resolvedTag: options.Tag);

        return data.Count == 0 ? null : data;
    }

    /// <summary>
    /// Builds the <c>data</c> payload for a tracked (non-actionable) notification: the options plus the resolved tag
    /// and correlation ID, so dismissal events can be matched to this specific notification.
    /// </summary>
    public static Dictionary<string, object?> BuildTrackedData(
        string resolvedTag,
        string correlationId,
        NotificationOptions? options)
    {
        var data = new Dictionary<string, object?>(StringComparer.Ordinal);
        ApplyOptions(data, options, resolvedTag);
        data[CorrelationIdField] = correlationId;
        return data;
    }

    public static BuiltActionablePayload<TAction> BuildActionableData<TAction>(
        string resolvedTag,
        string correlationId,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        NotificationOptions? options,
        ILogger? logger)
    {
        ArgumentNullException.ThrowIfNull(actions);
        if (actions.Count == 0)
        {
            throw new ArgumentException("At least one notification action must be provided.", nameof(actions));
        }

        var data = new Dictionary<string, object?>(StringComparer.Ordinal);
        ApplyOptions(data, options, resolvedTag);
        data[CorrelationIdField] = correlationId;

        var textInputCount = actions.OfType<NotificationAction<TAction>>().Count(a => a.IsTextInput);
        var useSingleReplyConvention = textInputCount == 1;
        if (textInputCount > 1)
        {
            logger?.LogWarning(
                "Notification '{Tag}' defines {Count} TextInput actions. Android Companion App only supports a single REPLY action; multiple text inputs are iOS-only.",
                resolvedTag,
                textInputCount);
        }

        var actionMap = new Dictionary<string, TAction>(StringComparer.Ordinal);
        var wireActions = new List<Dictionary<string, object?>>(actions.Count);
        var hasSingleTextInput = false;
        TAction? singleTextInputKey = default;

        for (var i = 0; i < actions.Count; i++)
        {
            switch (actions[i])
            {
                case NotificationAction<TAction> typedAction:
                {
                    string wireId;
                    if (typedAction.IsTextInput && useSingleReplyConvention)
                    {
                        wireId = ReplyActionId;
                        hasSingleTextInput = true;
                        singleTextInputKey = typedAction.Key;
                    }
                    else
                    {
                        wireId = $"nd:{correlationId}:{i}";
                    }

                    actionMap[wireId] = typedAction.Key;

                    var wireAction = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["action"] = wireId,
                        ["title"] = typedAction.Title
                    };

                    if (typedAction.IsTextInput)
                    {
                        wireAction["behavior"] = "textInput";
                        if (!string.IsNullOrEmpty(typedAction.TextInputPlaceholder))
                        {
                            wireAction["textInputPlaceholder"] = typedAction.TextInputPlaceholder;
                        }

                        if (!string.IsNullOrEmpty(typedAction.TextInputButtonTitle))
                        {
                            wireAction["textInputButtonTitle"] = typedAction.TextInputButtonTitle;
                        }
                    }

                    if (typedAction.Destructive)
                    {
                        wireAction["destructive"] = true;
                    }

                    if (typedAction.AuthenticationRequired)
                    {
                        wireAction["authenticationRequired"] = true;
                    }

                    if (!string.IsNullOrEmpty(typedAction.Icon))
                    {
                        wireAction["icon"] = typedAction.Icon;
                    }

                    wireActions.Add(wireAction);
                    break;
                }

                case NotificationUriAction<TAction> uriAction:
                {
                    var wireAction = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["action"] = UriActionId,
                        ["title"] = uriAction.Title,
                        ["uri"] = uriAction.Uri
                    };

                    if (!string.IsNullOrEmpty(uriAction.Icon))
                    {
                        wireAction["icon"] = uriAction.Icon;
                    }

                    wireActions.Add(wireAction);
                    break;
                }

                default:
                    throw new ArgumentException($"Unsupported notification action item type: {actions[i]?.GetType().Name ?? "null"}", nameof(actions));
            }
        }

        data["actions"] = wireActions;

        // Merge AdditionalData last so callers can override or add platform-specific fields.
        MergeAdditionalData(data, options?.AdditionalData);

        return new BuiltActionablePayload<TAction>(
            resolvedTag,
            data,
            actionMap,
            hasSingleTextInput,
            singleTextInputKey);
    }

    public static Dictionary<string, object?> BuildClearData(string tag) =>
        new(StringComparer.Ordinal)
        {
            ["tag"] = tag
        };

    private static void ApplyOptions(
        Dictionary<string, object?> data,
        NotificationOptions? options,
        string? resolvedTag)
    {
        if (!string.IsNullOrEmpty(resolvedTag))
        {
            data["tag"] = resolvedTag;
        }

        if (options is null)
        {
            return;
        }

        if (!string.IsNullOrEmpty(options.Group))
        {
            data["group"] = options.Group;
        }

        if (options.Camera is not null)
        {
            data["entity_id"] = options.Camera.EntityId;
            if (string.IsNullOrEmpty(options.ImageUrl))
            {
                data["image"] = $"/api/camera_proxy/{options.Camera.EntityId}";
            }
        }

        if (!string.IsNullOrEmpty(options.ImageUrl))
        {
            data["image"] = options.ImageUrl;
        }

        if (!string.IsNullOrEmpty(options.VideoUrl))
        {
            data["video"] = options.VideoUrl;
        }

        if (!string.IsNullOrEmpty(options.ClickActionUrl))
        {
            data["clickAction"] = options.ClickActionUrl;
            data["url"] = options.ClickActionUrl;
        }

        if (!string.IsNullOrEmpty(options.Channel))
        {
            data["channel"] = options.Channel;
        }

        if (!string.IsNullOrEmpty(options.Importance))
        {
            data["importance"] = options.Importance;
        }

        if (options.Sticky)
        {
            data["sticky"] = true;
        }

        if (options.Persistent)
        {
            data["persistent"] = true;
        }

        if (options.Critical)
        {
            data["ttl"] = 0;
            data["priority"] = "high";
            if (!data.ContainsKey("channel"))
            {
                data["channel"] = "alarm_stream";
            }

            data["push"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["interruption-level"] = "critical",
                ["sound"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["name"] = "default",
                    ["critical"] = 1,
                    ["volume"] = options.CriticalVolume ?? 1.0
                }
            };
        }

        // For non-actionable notifications, merge AdditionalData here.
        // Actionable notifications re-apply AdditionalData after setting `actions` so callers can still override anything.
        MergeAdditionalData(data, options.AdditionalData);
    }

    private static void MergeAdditionalData(
        Dictionary<string, object?> data,
        IDictionary<string, object?>? additionalData)
    {
        if (additionalData is null)
        {
            return;
        }

        foreach (var (key, value) in additionalData)
        {
            data[key] = value;
        }
    }
}
