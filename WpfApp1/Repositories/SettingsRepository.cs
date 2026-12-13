using System.Linq;
using GoPresenter.Data;
using LiteDB;

namespace GoPresenter.Repositories
{
    public static class SettingsRepository
    {
        private static ILiteCollection<SettingDocument> Col() => DatabaseService.LiteDb!.GetCollection<SettingDocument>("settings");

        public static string? GetValue(string key)
        {
            return Col().FindOne(s => s.Key == key)?.Value;
        }
        public static IReadOnlyDictionary<string,string> GetValues() => Col().FindAll()
            .GroupBy(setting=>setting.Key).ToDictionary(group=>group.Key,group=>group.Last().Value);

        public static void SetValue(string key, string value)
        {
            var col = Col();
            var doc = col.FindOne(s => s.Key == key);
            if (doc == null)
            {
                col.Insert(new SettingDocument { Key = key, Value = value });
            }
            else
            {
                doc.Value = value;
                col.Update(doc);
            }
        }
    }
}
