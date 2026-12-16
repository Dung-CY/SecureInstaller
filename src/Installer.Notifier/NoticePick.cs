#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Installer.Notifier
{
    public enum Kind { Important, Normal, Updates }

    public sealed class Pick
    {
        public Pick(Kind kind, string label, string title, string body, string noticeId)
        { Kind = kind; Label = label; Title = title; Body = body; NoticeId = noticeId; }
        public Kind Kind { get; private set; }
        public string Label { get; private set; }
        public string Title { get; private set; }
        public string Body { get; private set; }
        public string NoticeId { get; private set; }
    }

    [DataContract] class UpdateDto { [DataMember(Name = "name")] public string Name; [DataMember(Name = "version")] public string Version; }
    [DataContract] class NoticeDto
    {
        [DataMember(Name = "id")] public string Id;
        [DataMember(Name = "title")] public string Title;
        [DataMember(Name = "body")] public string Body;
        [DataMember(Name = "important")] public bool Important;
        [DataMember(Name = "to")] public string To;
        [DataMember(Name = "sent")] public string Sent;
    }
    [DataContract] class FileDto
    {
        [DataMember(Name = "updates")] public List<UpdateDto> Updates;
        [DataMember(Name = "notices")] public List<NoticeDto> Notices;
    }

    /// <summary>Which box to show. Pure logic, no WPF; also compiled into Installer.App.Tests.</summary>
    public static class NoticePick
    {
        // Own copies of Core's NoticeFile names (the notifier never references Core); a test keeps them equal.
        public const string FileName = "thong-bao.json", MarksDir = "thong-bao-da-doc", ReadExt = ".doc", ShownExt = ".hien";

        public static string Names(IList<string> names)
        {
            var s = string.Join(", ", names.Take(3));
            return names.Count > 3 ? s + " và " + (names.Count - 3) + " phần mềm khác" : s;
        }

        public static Pick Choose(string json, Func<string, bool> isRead, Func<string, bool> wasShown, DateTime today, DateTime? lastUpdateBoxDay)
        {
            FileDto f;
            try
            {
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json ?? "")))
                    f = (FileDto)new DataContractJsonSerializer(typeof(FileDto)).ReadObject(ms);
            }
            catch (Exception) { return null; }
            if (f == null) return null;

            var live = (f.Notices ?? new List<NoticeDto>()).Where(n => n != null && !string.IsNullOrEmpty(n.Id) && !Expired(n, today))
                .OrderByDescending(n => n.Sent ?? "").ToList();
            var imp = live.FirstOrDefault(n => n.Important && !isRead(n.Id));
            if (imp != null) return new Pick(Kind.Important, "Thông báo từ quản trị · Quan trọng", imp.Title, imp.Body, imp.Id);
            var nor = live.FirstOrDefault(n => !n.Important && !wasShown(n.Id));
            if (nor != null) return new Pick(Kind.Normal, "Thông báo từ quản trị · Thường", nor.Title, nor.Body, nor.Id);

            var ups = (f.Updates ?? new List<UpdateDto>()).Where(u => u != null && u.Name != null).Select(u => u.Name).ToList();
            if (ups.Count > 0 && (!lastUpdateBoxDay.HasValue || lastUpdateBoxDay.Value.Date != today.Date))
                return new Pick(Kind.Updates, "Phần mềm", ups.Count + " phần mềm cần cập nhật", Names(ups) + ". Bấm để mở SecureInstaller và cập nhật.", null);
            return null;
        }

        static bool Expired(NoticeDto n, DateTime today)
        {
            DateTime to;
            return DateTime.TryParseExact(n.To, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out to) && to.Date < today.Date;
        }
    }
}
