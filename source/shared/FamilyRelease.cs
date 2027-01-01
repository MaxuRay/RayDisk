using System.IO;
using System.Text;
using System.Web.Script.Serialization;

// Only the top-level ledger belongs to the product. upstream.history is archival.
internal sealed class FamilyRelease
{
    public string name { get; set; }
    public string displayNameZh { get; set; }
    public string code { get; set; }
    public string version { get; set; }
    public string build { get; set; }
    public Entry[] history { get; set; }
    public Origin upstream { get; set; }

    public sealed class Origin
    {
        public string name { get; set; }
        public string version { get; set; }
    }
    public sealed class Entry
    {
        public string type { get; set; }
        public bool isRename { get; set; }
        public string renameReason { get; set; }
        public string previousVersion { get; set; }
        public string archiveSource { get; set; }
        public string time { get; set; }
        public string version { get; set; }
        public string[] changes { get; set; }
        public string originalVersion { get; set; }
        public string sourceBranch { get; set; }
    }
    internal static FamilyRelease Read(string file)
    {
        using(var stream=typeof(FamilyRelease).Assembly.GetManifestResourceStream("PublicHistory"))
        using(var reader=new StreamReader(stream, Encoding.UTF8))
            return new JavaScriptSerializer().Deserialize<FamilyRelease>(reader.ReadToEnd());
    }
}
