using System;
using System.Reflection;
using System.Text.Json;

namespace UnityExplorer.MCPBridge
{
    public partial class MCPBridge
    {
        private readonly WatchJobs _watches = new WatchJobs();
        private readonly System.Diagnostics.Stopwatch _watchClock = System.Diagnostics.Stopwatch.StartNew();

        private static int WatchInt(MCPRequest request, string key, int fallback)
        {
            JsonElement value;
            if (!(request.Params is JsonElement json) || !json.TryGetProperty(key, out value)) return fallback;
            int number;
            if (value.ValueKind != JsonValueKind.Number || !int.TryParse(value.GetRawText(), out number))
                throw new ArgumentException(key + " must be an integer.");
            return number;
        }

        private MCPResponse HandleStartWatch(MCPRequest request)
        {
            string handle = ExtractHandleText(request);
            string session, error;
            int id;
            string member = (ExtractString(request, "member") ?? "").Trim();
            if (!Handle.TryParse(handle, out session, out id) || session == null || member.Length == 0)
                return InvalidParams("Supply a session handle and a member.");
            var obj = FindObjectById(id);
            if (obj == null) return ToolError("STALE_HANDLE", StaleHandleError(id));
            FieldInfo field;
            PropertyInfo prop;
            if (!MemberTools.TryResolveMember(ConcreteType(obj), member, out field, out prop, out error))
                return InvalidParams(error);
            var getter = prop == null ? null : prop.GetGetMethod(true);
            if (field != null ? field.IsStatic : getter == null || getter.IsStatic)
                return InvalidParams("Watch requires an instance field or readable instance property.");
            var type = field != null ? field.FieldType : prop.PropertyType;
            if (!MemberTools.IsScalar(type) || MemberTools.IsPointerLike(type))
                return ToolError("UNSUPPORTED_VALUE", "Watch requires a scalar value.");
            try
            {
                var data = _watches.Start(session, handle, member, () =>
                {
                    if (obj == null) throw new Exception("Watched object was destroyed.");
                    return field != null ? field.GetValue(obj) : prop.GetValue(obj, null);
                }, WatchInt(request, "interval_ms", 250), WatchInt(request, "timeout_ms", 60000),
                    _watchClock.ElapsedMilliseconds);
                return new MCPResponse { Success = true, Data = data };
            }
            catch (ArgumentException ex) { return InvalidParams(ex.Message); }
            catch (InvalidOperationException ex) { return ToolError("WATCH_LIMIT", ex.Message); }
            catch (NotSupportedException ex) { return ToolError("UNSUPPORTED_VALUE", ex.Message); }
            catch (Exception ex) { return ToolError("READ_FAILED", ex.GetBaseException().Message); }
        }

        private MCPResponse HandleGetWatch(MCPRequest request, bool stop)
        {
            string id = ExtractString(request, "watch_id");
            if (string.IsNullOrEmpty(id)) return InvalidParams("Missing watch_id.");
            try
            {
                var data = _watches.Get(id, SessionId, _watchClock.ElapsedMilliseconds, stop,
                    WatchInt(request, "cursor", 0), WatchInt(request, "limit", WatchJobs.MaxPage));
                if (data == null) return ToolError("WATCH_NOT_FOUND", "Unknown or evicted watch on this bridge.");
                return new MCPResponse { Success = true, Data = data };
            }
            catch (ArgumentException ex) { return InvalidParams(ex.Message); }
        }
    }
}
