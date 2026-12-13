namespace NetDaemon.HassModel.Notifications.Internal;

/// <summary>
/// The Companion App <c>data</c> payload of an actionable notification, plus the mapping from wire action IDs back to action keys.
/// </summary>
internal sealed record ActionablePayload<TAction>(
    Dictionary<string, object?> Data,
    Dictionary<string, TAction> ActionMap);

/// <summary>
/// Builds Home Assistant notify service payloads.
/// </summary>
internal static class NotificationPayloadBuilder
{
    public const string ClearNotificationMessage = "clear_notification";
    public const string ReplyActionId = "REPLY";
    public const string UriActionId = "URI";
    public const string CorrelationIdField = "nd_correlation_id";

    /// <summary>
    /// Builds the service data for a notify service or <c>notify.send_message</c>. <c>title</c> and <c>data</c> are only
    /// added when present, so a plain message works with every notify target.
    /// </summary>
    public static Dictionary<string, object?> BuildServicePayload(string message, string? title, IReadOnlyDictionary<string, object?>? data)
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

    /// <summary>
    /// Builds the Companion App <c>data</c> payload for a tagged notification without actions.
    /// </summary>
    public static Dictionary<string, object?> BuildData(string tag, string correlationId, NotificationOptions? options)
    {
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["tag"] = tag
        };

        ApplyOptions(data, options);
        data[CorrelationIdField] = correlationId;
        MergeAdditionalData(data, options?.AdditionalData);
        return data;
    }

    /// <summary>
    /// Builds the Companion App <c>data</c> payload for a tagged notification with actions.
    /// </summary>
    /// <remarks>
    /// Button actions get the wire ID <c>nd:{correlationId}:{index}</c>, so they are unique per notification. When there is
    /// exactly one text input it uses the <c>REPLY</c> action ID, which is the only text input Android supports; with several
    /// text inputs (iOS only) each gets a unique wire ID.
    /// </remarks>
    public static ActionablePayload<TAction> BuildActionableData<TAction>(
        string tag,
        string correlationId,
        IReadOnlyList<NotificationAction<TAction>> actions,
        NotificationOptions? options)
    {
        ArgumentNullException.ThrowIfNull(actions);
        if (actions.Count == 0)
        {
            throw new ArgumentException("At least one notification action must be provided.", nameof(actions));
        }

        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["tag"] = tag
        };

        ApplyOptions(data, options);
        data[CorrelationIdField] = correlationId;

        var useReplyConvention = actions.OfType<NotificationTextInputAction<TAction>>().Count() == 1;
        var actionMap = new Dictionary<string, TAction>(StringComparer.Ordinal);
        var wireActions = new List<Dictionary<string, object?>>(actions.Count);

        for (var i = 0; i < actions.Count; i++)
        {
            switch (actions[i])
            {
                case NotificationButtonAction<TAction> button:
                {
                    var wireId = $"nd:{correlationId}:{i}";
                    actionMap[wireId] = button.Key;
                    wireActions.Add(BuildWireAction(wireId, button, button.Destructive, button.AuthenticationRequired));
                    break;
                }

                case NotificationTextInputAction<TAction> textInput:
                {
                    var wireId = useReplyConvention ? ReplyActionId : $"nd:{correlationId}:{i}";
                    actionMap[wireId] = textInput.Key;

                    var wireAction = BuildWireAction(wireId, textInput, textInput.Destructive, textInput.AuthenticationRequired);
                    wireAction["behavior"] = "textInput";
                    if (!string.IsNullOrEmpty(textInput.TextInputPlaceholder))
                    {
                        wireAction["textInputPlaceholder"] = textInput.TextInputPlaceholder;
                    }

                    if (!string.IsNullOrEmpty(textInput.TextInputButtonTitle))
                    {
                        wireAction["textInputButtonTitle"] = textInput.TextInputButtonTitle;
                    }

                    wireActions.Add(wireAction);
                    break;
                }

                case NotificationUriAction<TAction> uriAction:
                {
                    var wireAction = BuildWireAction(UriActionId, uriAction, destructive: false, authenticationRequired: false);
                    wireAction["uri"] = uriAction.Uri;
                    wireActions.Add(wireAction);
                    break;
                }

                default:
                    throw new ArgumentException($"Unsupported notification action item type: {actions[i]?.GetType().Name ?? "null"}", nameof(actions));
            }
        }

        data["actions"] = wireActions;

        // Merge AdditionalData last so callers can override or add any platform-specific field.
        MergeAdditionalData(data, options?.AdditionalData);

        return new ActionablePayload<TAction>(data, actionMap);
    }

    public static Dictionary<string, object?> BuildClearData(string tag) =>
        new(StringComparer.Ordinal)
        {
            ["tag"] = tag
        };

    private static Dictionary<string, object?> BuildWireAction<TAction>(
        string wireId,
        NotificationAction<TAction> action,
        bool destructive,
        bool authenticationRequired)
    {
        var wireAction = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["action"] = wireId,
            ["title"] = action.Title
        };

        if (destructive)
        {
            wireAction["destructive"] = true;
        }

        if (authenticationRequired)
        {
            wireAction["authenticationRequired"] = true;
        }

        if (!string.IsNullOrEmpty(action.Icon))
        {
            wireAction["icon"] = action.Icon;
        }

        return wireAction;
    }

    private static void ApplyOptions(Dictionary<string, object?> data, NotificationOptions? options)
    {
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
            data["image"] = $"/api/camera_proxy/{options.Camera.EntityId}";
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
            data.TryAdd("channel", "alarm_stream");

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
    }

    private static void MergeAdditionalData(Dictionary<string, object?> data, IDictionary<string, object?>? additionalData)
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
