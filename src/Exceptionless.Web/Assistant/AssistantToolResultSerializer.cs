using System.Text.Json;
using System.Text.Json.Nodes;

namespace Exceptionless.Web.Assistant;

internal static class AssistantToolResultSerializer
{
    public static string Serialize(string toolName, object result, JsonSerializerOptions serializerOptions)
    {
        var root = JsonSerializer.SerializeToNode(result, serializerOptions);
        if (root?["data"] is not JsonObject data)
        {
            return root?.ToJsonString(serializerOptions) ?? "null";
        }

        if (toolName is "get_stack_grouping" or "find_duplicate_stacks" or "merge_stacks" or "separate_stack" or "test_stacking_rules")
        {
            AddStackWebUrls(data);
        }
        else if (data["items"] is JsonArray items)
        {
            foreach (var item in items.OfType<JsonObject>())
                AddWebUrl(toolName, item);
        }
        else if (toolName == "count_events" && data["groups"] is JsonArray groups && data["group_by"]?.GetValue<string>() == "stack")
        {
            // Stack groups are keyed by stack id, so each one links to its stack like a search result does.
            foreach (var group in groups.OfType<JsonObject>())
            {
                if (group["key"]?.GetValue<string>() is { Length: > 0 } stackId)
                    group["webUrl"] = AssistantRoutes.Stack(stackId);
            }
        }
        else
        {
            AddWebUrl(toolName, data);
        }

        return root.ToJsonString(serializerOptions);
    }

    /// <summary>Everything with an id in these results is a stack, at any depth.</summary>
    private static void AddStackWebUrls(JsonNode? node)
    {
        if (node is JsonArray items)
        {
            foreach (var item in items)
                AddStackWebUrls(item);

            return;
        }

        if (node is not JsonObject value)
            return;

        foreach (var property in value)
            AddStackWebUrls(property.Value);

        if (value["title"] is not null && value["id"]?.GetValue<string>() is { Length: > 0 } stackId)
            value["webUrl"] = AssistantRoutes.Stack(stackId);
    }

    private static void AddWebUrl(string toolName, JsonObject item)
    {
        string? id = item["id"]?.GetValue<string>();
        if (String.IsNullOrWhiteSpace(id))
        {
            return;
        }

        string? webUrl = toolName switch
        {
            "get_event" or "get_stack_events" when item["stack_id"]?.GetValue<string>() is { Length: > 0 } stackId => AssistantRoutes.Event(stackId, id),
            "get_stack" or "search_stacks" => AssistantRoutes.Stack(id),
            "get_project_setup" => AssistantRoutes.ProjectConfigure(id),
            "list_projects" => AssistantRoutes.ProjectStacks(id),
            "get_stacking_rules" or "update_stacking_rules" => AssistantRoutes.ProjectStacking(id),
            "list_saved_views" or "create_saved_view" or "update_saved_view"
                when item["view_type"]?.GetValue<string>() is { Length: > 0 } viewType && item["slug"]?.GetValue<string>() is { Length: > 0 } slug
                => AssistantRoutes.SavedView(viewType, slug, id),
            _ => null
        };

        if (webUrl is not null)
            item["webUrl"] = webUrl;
    }
}
