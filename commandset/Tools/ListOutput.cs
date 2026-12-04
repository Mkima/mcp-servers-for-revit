using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Tools
{
    /// <summary>The filters and paging shared by the list tools.</summary>
    internal static class ListOutput
    {
        private const int DefaultLimit = 50;

        /// <summary>True without 'name_contains', or when one of the names contains it.</summary>
        public static bool NameMatches(JObject args, params string[] names)
        {
            var part = (string)args["name_contains"];
            return string.IsNullOrEmpty(part)
                   || names.Any(n => n?.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>True without 'categories', or when one is this category's name or OST_ name.</summary>
        public static bool CategoryMatches(JObject args, Category category)
        {
            var wanted = args["categories"] as JArray;
            if (wanted == null || wanted.Count == 0) return true;
            if (category == null) return false;
            var builtIn = ((BuiltInCategory)category.Id.GetValue()).ToString();
            return wanted.Select(w => (string)w).Any(w =>
                string.Equals(w, category.Name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(w, builtIn, StringComparison.OrdinalIgnoreCase));
        }

        public static bool Wants(JObject args, string field) =>
            (args["fields"] as JArray)?.Any(f => (string)f == field) ?? false;

        public static bool SummaryOnly(JObject args) => (bool?)args["summary_only"] ?? false;

        /// <summary>{name: count}, in name order.</summary>
        public static JObject Counts(IEnumerable<string> names) =>
            new JObject(names.GroupBy(n => n).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new JProperty(g.Key, g.Count())));

        /// <summary>Adds 'total' and the first 'limit' rows, reduced to 'fields' when given.</summary>
        public static void Page(JObject result, string name, IReadOnlyCollection<JObject> rows, JObject args)
        {
            var page = rows.Take((int?)args["limit"] ?? DefaultLimit).ToList();
            if (args["fields"] is JArray fields && fields.Count > 0)
                foreach (var row in page)
                    foreach (var property in row.Properties().ToList())
                        if (!Wants(args, property.Name)) property.Remove();
            result["total"] = rows.Count;
            result[name] = new JArray(page);
        }
    }
}
