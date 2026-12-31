using System;
using System.Collections;
using System.Reflection;
using System.Text;

namespace Kspsr.KspMod
{
    // Unity 2019 drops nested DTOs from dynamically loaded KSP assemblies.
    // KSP's managed JSON parser has no such restriction or extra DLL dependencies.
    internal static class WireJson
    {
        public static T FromJson<T>(string json) where T : class
        {
            var decoded = Decoder.Decode(json);
            if (!(decoded is Hashtable)) throw new FormatException("Expected a JSON object.");
            var value = (T)Read(decoded, typeof(T), "$", 0);
            var list = value as ChallengeList;
            if (list != null)
            {
                if (list.items == null) throw new FormatException("Challenge list must contain an items array; use [] for an empty catalog.");
                foreach (var challenge in list.items) ValidateChallenge(challenge);
            }
            var detail = value as Challenge;
            if (detail != null) ValidateChallenge(detail);
            var parameters = value as ChallengeParameters;
            if (parameters != null) ValidateParameters(parameters, (Hashtable)decoded);
            var issued = value as AttemptIssued;
            if (issued != null)
            {
                var source = (Hashtable)decoded;
                foreach (var field in new[] { "attemptId", "runId", "credential", "issuedAtUtc", "expiresAtUtc", "rulesSha256", "policyVersion", "parameters", "rules" })
                    if (!source.ContainsKey(field)) throw new FormatException("Attempt response is missing " + field + ".");
                if (!(source["parameters"] is Hashtable) || !(source["rules"] is Hashtable)) throw new FormatException("Attempt parameters and rules must be objects.");
                ValidateParameters(issued.parameters, (Hashtable)source["parameters"]);
                AttemptClientPolicy.ValidateIssued(issued);
            }
            var board = value as Leaderboard;
            if (board != null && board.items == null) throw new FormatException("Leaderboard must contain an items array.");
            if (value is DiscardActiveSoloReply && !((Hashtable)decoded).ContainsKey("discarded"))
                throw new FormatException("Solo recovery response is missing its result.");
            return value;
        }

        public static string ToJson(object value, bool pretty = false)
        {
            // KSP's encoder emits compact JSON; whitespace is immaterial to retry files.
            var json = EdyCommonTools.MiniJSON.jsonEncode(Write(value, 0));
            if (json == null) throw new FormatException("Could not encode JSON.");
            return json;
        }

        private static object Read(object value, Type type, string path, int depth)
        {
            if (depth > 64) throw new FormatException("JSON nesting exceeds 64 levels.");
            var nullable = Nullable.GetUnderlyingType(type);
            if (nullable != null) return value == null ? null : Read(value, nullable, path, depth + 1);
            if (value == null)
            {
                if (type.IsValueType) throw new FormatException(path + " must not be null.");
                return null;
            }
            if (type == typeof(string) && value is string || type == typeof(bool) && value is bool) return value;
            if (value is double && (type == typeof(double) || type == typeof(int)))
            {
                var number = (double)value;
                if (double.IsNaN(number) || double.IsInfinity(number)) throw new FormatException(path + " must be finite.");
                if (type == typeof(double)) return number;
                if (number >= int.MinValue && number <= int.MaxValue && number == Math.Truncate(number)) return (int)number;
            }
            if (type.IsArray && value is ArrayList)
            {
                var source = (ArrayList)value;
                var element = type.GetElementType();
                var result = Array.CreateInstance(element, source.Count);
                for (var i = 0; i < source.Count; i++) result.SetValue(Read(source[i], element, path + "[" + i + "]", depth + 1), i);
                return result;
            }
            if (type.IsClass && !type.IsArray && type != typeof(string) && value is Hashtable)
            {
                var source = (Hashtable)value;
                var result = Activator.CreateInstance(type, true);
                foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public))
                    if (source.ContainsKey(field.Name)) field.SetValue(result, Read(source[field.Name], field.FieldType, path + "." + field.Name, depth + 1));
                return result;
            }
            throw new FormatException(path + " has the wrong JSON type for " + type.Name + ".");
        }

        private static object Write(object value, int depth)
        {
            if (depth > 64) throw new FormatException("JSON nesting exceeds 64 levels.");
            if (value == null || value is string || value is bool || value is int) return value;
            if (value is double)
            {
                var number = (double)value;
                if (double.IsNaN(number) || double.IsInfinity(number)) throw new FormatException("JSON numbers must be finite.");
                return value;
            }
            var array = value as Array;
            if (array != null)
            {
                var result = new ArrayList();
                foreach (var item in array) result.Add(Write(item, depth + 1));
                return result;
            }
            if (!value.GetType().IsClass) throw new FormatException("Unsupported JSON field type: " + value.GetType().Name + ".");
            var fields = new Hashtable();
            foreach (var field in value.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public))
                fields.Add(field.Name, Write(field.GetValue(value), depth + 1));
            return fields;
        }

        private static void ValidateParameters(ChallengeParameters value, Hashtable source)
        {
            var required = new[] { "challengeId", "challengeVersion", "seed", "budgetTier", "budgetLimitFunds", "initialUniversalTime" };
            foreach (var field in required)
                if (!source.ContainsKey(field)) throw new FormatException("Challenge parameters are missing " + field + "; refresh the current API.");
            if (value.seed < 0 || value.challengeVersion < 1 || string.IsNullOrWhiteSpace(value.challengeId) ||
                (value.challengeId == PlaneRaceRules.Id ? !PlaneRaceRules.ParametersValid(value) : !source.ContainsKey("deltaVLimitMps") || value.deltaVLimitMps <= 0) || value.budgetLimitFunds <= 0 || string.IsNullOrWhiteSpace(value.budgetTier) || value.initialUniversalTime < 0)
                throw new FormatException("Challenge parameters have invalid seeded limits or initial universal time.");
            if (value.challengeId == "first-dock")
            {
                var setupFields = new[] { "setupRevision", "targetTemplateId", "targetTemplateSha256", "targetTemplatePath", "targetTemplateName", "targetDockingPartNames", "targetCompatiblePortCount", "targetBody", "targetAltitudeM", "targetInclinationDeg", "targetEccentricity", "targetLanDeg", "targetArgumentOfPeriapsisDeg", "targetMeanAnomalyAtEpochRad", "targetEpochUniversalTime", "dockingPartName", "dockingNodeType" };
                foreach (var field in setupFields)
                    if (!source.ContainsKey(field)) throw new FormatException("First to Dock parameters are missing " + field + ".");
                if (value.targetDockingPartNames == null || value.targetDockingPartNames.Length == 0 ||
                    value.targetCompatiblePortCount < 1 || string.IsNullOrWhiteSpace(value.targetTemplatePath) || string.IsNullOrWhiteSpace(value.targetTemplateName))
                    throw new FormatException("First to Dock selected target identity/ports are invalid.");
            }
        }

        private static void ValidateChallenge(Challenge value)
        {
            if (value == null || string.IsNullOrWhiteSpace(value.id) || value.version < 1 ||
                string.IsNullOrWhiteSpace(value.displayName) || value.description == null)
                throw new FormatException("Challenge entry must have an id, positive version, name and description.");
            var presentation = value.rules == null ? null : value.rules.presentation;
            if (presentation == null || string.IsNullOrWhiteSpace(presentation.objective) ||
                presentation.steps == null || presentation.steps.Length == 0 ||
                string.IsNullOrWhiteSpace(presentation.limits) || string.IsNullOrWhiteSpace(presentation.timing))
                throw new FormatException("Challenge entry is missing its shared KSPSR brief; refresh the current challenge catalog.");
        }

        private sealed class Decoder : EdyCommonTools.MiniJSON
        {
            public static object Decode(string json)
            {
                if (string.IsNullOrWhiteSpace(json)) throw new FormatException("Response body is empty.");
                // KSP's MiniJSON does not decode escaped plus signs. ASP.NET
                // emits them in DateTimeOffset values (e.g. \\u002B00:00), so
                // normalize the JSON escape while preserving literal \\\\u002B.
                var normalized = new StringBuilder(json.Length);
                var quoted = false;
                for (var position = 0; position < json.Length; position++)
                {
                    var current = json[position];
                    if (current == '"') { quoted = !quoted; normalized.Append(current); continue; }
                    if (quoted && current == '\\' && position + 1 < json.Length)
                    {
                        if (position + 5 < json.Length && json[position + 1] == 'u' && json[position + 2] == '0' && json[position + 3] == '0' && json[position + 4] == '2' && (json[position + 5] == 'b' || json[position + 5] == 'B'))
                        { normalized.Append('+'); position += 5; continue; }
                        normalized.Append(current); normalized.Append(json[++position]); continue;
                    }
                    normalized.Append(current);
                }
                var chars = normalized.ToString().ToCharArray();
                var index = 0;
                var success = true;
                var value = parseValue(chars, ref index, ref success);
                eatWhitespace(chars, ref index);
                if (!success || index != chars.Length) throw new FormatException("Malformed JSON at character " + index + ".");
                return value;
            }
        }
    }
}
