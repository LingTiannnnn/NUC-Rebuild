using System;
using System.Collections;
using System.Collections.Generic;

namespace NUCFix.Ui
{
    internal sealed class CatalogItem
    {
        public readonly string Group;
        public readonly string Id;
        public readonly string Feature;
        public readonly bool TakenOver;

        public CatalogItem(string group, string id, string feature, bool takenOver)
        {
            Group = group;
            Id = id;
            Feature = feature;
            TakenOver = takenOver;
        }
    }

    internal sealed class CatalogModel
    {
        private readonly Dictionary<string, List<CatalogItem>> _groups;

        public bool Present { get; private set; }
        public int ItemCount { get; private set; }
        public int TakenOverCount { get; private set; }

        private CatalogModel()
        {
            _groups = new Dictionary<string, List<CatalogItem>>(StringComparer.Ordinal);
        }

        public static CatalogModel Parse(Dictionary<string, object> snapshot)
        {
            CatalogModel model = new CatalogModel();
            if (snapshot == null) return model;

            object value;
            if (!snapshot.TryGetValue("catalog", out value)) return model;
            Dictionary<string, object> catalog = value as Dictionary<string, object>;
            if (catalog == null) return model;

            object groupsValue;
            if (!catalog.TryGetValue("groups", out groupsValue)) return model;
            IList groups = groupsValue as IList;
            if (groups == null) return model;

            model.Present = true;
            foreach (object groupValue in groups)
            {
                Dictionary<string, object> group = groupValue as Dictionary<string, object>;
                if (group == null) continue;

                string key = UiState.GetString(group, "key");
                if (string.IsNullOrEmpty(key)) continue;

                object itemsValue;
                if (!group.TryGetValue("items", out itemsValue)) continue;
                IList items = itemsValue as IList;
                if (items == null) continue;

                List<CatalogItem> list = new List<CatalogItem>();
                foreach (object itemValue in items)
                {
                    Dictionary<string, object> item = itemValue as Dictionary<string, object>;
                    if (item == null) continue;

                    string id = UiState.GetString(item, "id");
                    if (string.IsNullOrEmpty(id)) continue;

                    CatalogItem catalogItem = new CatalogItem(
                        key, id, UiState.GetString(item, "feature"), UiState.GetBool(item, "takenOver"));
                    list.Add(catalogItem);
                    model.ItemCount++;
                    if (catalogItem.TakenOver) model.TakenOverCount++;
                }
                model._groups[key] = list;
            }
            return model;
        }

        public static HashSet<string> FeatureSet(Dictionary<string, object> snapshot)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.Ordinal);
            string features = UiState.GetString(snapshot, "features");
            string[] parts = features.Split(',');
            foreach (string part in parts)
            {
                string trimmed = part.Trim();
                if (trimmed.Length > 0) set.Add(trimmed);
            }
            return set;
        }

        public bool HasGroup(string key)
        {
            return _groups.ContainsKey(key);
        }

        public List<CatalogItem> Items(string key)
        {
            List<CatalogItem> items;
            return _groups.TryGetValue(key, out items) ? items : new List<CatalogItem>();
        }

        public bool Supports(CatalogItem item, HashSet<string> features, bool connected)
        {
            if (!connected || item == null) return false;
            if (string.IsNullOrEmpty(item.Feature)) return true;
            return features != null && features.Contains(item.Feature);
        }

        // The feature list is authoritative only after GetSupportedFeatures succeeds; Core
        // reports failure as featureCount<0, and a missing key is unknown by contract.
        public static bool FeaturesKnown(Dictionary<string, object> snapshot)
        {
            if (snapshot == null || !snapshot.ContainsKey("featureCount")) return false;
            return UiState.GetInt(snapshot, "featureCount") >= 0;
        }

        public string GroupState(string key, HashSet<string> features, bool connected, bool featuresKnown)
        {
            if (!Present || !_groups.ContainsKey(key)) return "unknown";

            bool anyTaken = false;
            bool anySupported = false;
            bool anyUnknown = false;
            List<CatalogItem> items = _groups[key];
            foreach (CatalogItem item in items)
            {
                if (!item.TakenOver) continue;
                anyTaken = true;
                if (Supports(item, features, connected)) anySupported = true;
                else if (!featuresKnown && !string.IsNullOrEmpty(item.Feature)) anyUnknown = true;
            }

            if (!anyTaken) return "pending";
            if (anySupported) return "ready";
            return anyUnknown ? "unknown" : "unsupported";
        }
    }
}
