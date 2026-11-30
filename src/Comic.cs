using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;

namespace Shujian
{
    public enum PageSide { Auto, Left, Right, Center }

    public sealed class ComicPage
    {
        public string Id, Document, Image;
        public PageSide Side;
        public bool Cover, Wide;
        public bool Centered { get { return Cover || Wide || Side == PageSide.Center; } }
    }

    public sealed class ComicLink
    {
        public string Title { get; set; }
        public int Index;
    }

    public sealed class Comic
    {
        public string Path, Title;
        public bool RightToLeft;
        public List<ComicPage> Pages = new List<ComicPage>();
        public List<ComicLink> Contents = new List<ComicLink>();

        public static Comic Read(string path, CancellationToken token)
        {
            var comic = new Comic { Path = path };
            using (var archive = Open(path))
            {
                var container = Xml(archive, "META-INF/container.xml");
                var root = Descendants(container, "rootfile").FirstOrDefault();
                if (root == null) throw new InvalidDataException("EPUB 缺少书籍清单。");
                string packagePath = Resolve("", Attribute(root, "full-path"));
                var package = Xml(archive, packagePath);
                var spine = Descendants(package, "spine").First();
                var direction = Attribute(spine, "page-progression-direction");
                comic.RightToLeft = direction == "rtl" ||
                    ((direction == "" || direction == "default") && Attribute(spine, "kmoe-pagedirect") == "rtl");
                var title = Descendants(package, "title").FirstOrDefault();
                comic.Title = title == null || String.IsNullOrWhiteSpace(title.Value) ? System.IO.Path.GetFileNameWithoutExtension(path) : title.Value;
                var manifest = Descendants(package, "manifest").First().Elements()
                    .Where(x => x.Name.LocalName == "item").ToDictionary(x => Attribute(x, "id"), StringComparer.Ordinal);
                var coverMeta = Descendants(package, "meta").FirstOrDefault(x => Attribute(x, "name") == "cover");
                var coverItem = manifest.Values.FirstOrDefault(x => Has(x, "cover-image"));
                if (coverItem == null && coverMeta != null) manifest.TryGetValue(Attribute(coverMeta, "content"), out coverItem);
                string coverImage = coverItem == null ? null : Resolve(packagePath, Attribute(coverItem, "href"));
                var guideCover = Descendants(package, "reference").FirstOrDefault(x => Attribute(x, "type") == "cover");
                string coverDocument = guideCover == null ? null : Resolve(packagePath, Attribute(guideCover, "href"));
                foreach (var itemRef in spine.Elements().Where(x => x.Name.LocalName == "itemref"))
                {
                    token.ThrowIfCancellationRequested();
                    if (Attribute(itemRef, "linear") == "no") continue;
                    string id = Attribute(itemRef, "idref");
                    XElement item;
                    if (!manifest.TryGetValue(id, out item)) throw new InvalidDataException("EPUB 中找不到书页 " + id + "。");
                    var page = new ComicPage { Id = id, Document = Resolve(packagePath, Attribute(item, "href")), Side = ReadSide(itemRef) };
                    var media = Attribute(item, "media-type");
                    if (media.StartsWith("image/", StringComparison.Ordinal) && media != "image/svg+xml") page.Image = page.Document;
                    else
                    {
                        var document = Xml(archive, page.Document);
                        var images = document.Descendants().Where(x => x.Name.LocalName == "image" || x.Name.LocalName == "img").ToList();
                        if (images.Count != 1) throw new InvalidDataException("当前支持每个书页包含一张图片的 EPUB 漫画。书页：" + (comic.Pages.Count + 1));
                        var image = images[0];
                        var reference = image.Attributes().FirstOrDefault(x => x.Name.LocalName == (image.Name.LocalName == "img" ? "src" : "href"));
                        page.Image = Resolve(page.Document, reference == null ? "" : reference.Value);
                        var viewport = Descendants(document, "meta").FirstOrDefault(x => Attribute(x, "name") == "viewport");
                        page.Wide = viewport != null && WideViewport(Attribute(viewport, "content"));
                    }
                    var imageEntry = Entry(archive, page.Image);
                    if (imageEntry == null) throw new InvalidDataException("EPUB 中找不到第 " + (comic.Pages.Count + 1) + " 页的图片。");
                    page.Wide = page.Wide || ImageIsWide(imageEntry);
                    page.Cover = comic.Pages.Count == 0 &&
                        (page.Image == coverImage || page.Document == coverDocument ||
                         id.IndexOf("cover", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         System.IO.Path.GetFileNameWithoutExtension(page.Image).Equals("cover", StringComparison.OrdinalIgnoreCase));
                    comic.Pages.Add(page);
                }
                if (comic.Pages.Count == 0) throw new InvalidDataException("EPUB 中没有可阅读的漫画页。");
                comic.ReadContents(archive, packagePath, manifest, spine);
            }
            return comic;
        }

        void ReadContents(ZipArchive archive, string packagePath, Dictionary<string, XElement> manifest, XElement spine)
        {
            var nav = manifest.Values.FirstOrDefault(x => Has(x, "nav"));
            XElement ncx;
            if (!manifest.TryGetValue(Attribute(spine, "toc"), out ncx))
                ncx = manifest.Values.FirstOrDefault(x => Attribute(x, "media-type") == "application/x-dtbncx+xml");
            var pages = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < Pages.Count; i++)
                if (!pages.ContainsKey(Pages[i].Document)) pages.Add(Pages[i].Document, i);
            foreach (var item in new[] { nav, ncx }.Where(x => x != null))
            {
                try
                {
                    string path = Resolve(packagePath, Attribute(item, "href"));
                    var document = Xml(archive, path);
                    if (item == nav)
                    {
                        var toc = Descendants(document, "nav").FirstOrDefault(x => x.Attributes().Any(a =>
                            a.Name.LocalName == "type" && a.Value.Split(' ').Contains("toc")));
                        if (toc != null)
                            foreach (var link in Descendants(toc, "a")) AddLink(pages, path, Attribute(link, "href"), link.Value);
                    }
                    else
                    {
                        foreach (var point in Descendants(document, "navPoint"))
                        {
                            var label = point.Elements().FirstOrDefault(x => x.Name.LocalName == "navLabel");
                            var content = point.Elements().FirstOrDefault(x => x.Name.LocalName == "content");
                            if (label != null && content != null) AddLink(pages, path, Attribute(content, "src"), label.Value);
                        }
                    }
                    if (Contents.Count > 0) return;
                }
                catch (XmlException) { }
                catch (InvalidDataException) { }
            }
        }
        void AddLink(Dictionary<string, int> pages, string from, string href, string title)
        {
            int index;
            try
            {
                if (pages.TryGetValue(Resolve(from, href), out index) && !String.IsNullOrWhiteSpace(title))
                    Contents.Add(new ComicLink { Index = index, Title = title.Trim() });
            }
            catch (InvalidDataException) { }
        }

        public BitmapSource Image(int page, int thumbnailWidth = 0)
        {
            using (var zip = Open(Path))
            using (var stream = ImageEntry(zip, Pages[page].Image).Open())
            using (var bytes = new MemoryStream())
            {
                stream.CopyTo(bytes);
                bytes.Position = 0;
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                if (thumbnailWidth > 0) bitmap.DecodePixelWidth = thumbnailWidth;
                bitmap.StreamSource = bytes;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
        }
        static ZipArchive Open(string path)
        {
            var stream = File.OpenRead(path);
            try { return new ZipArchive(stream, ZipArchiveMode.Read); }
            catch { stream.Dispose(); throw; }
        }
        static ZipArchiveEntry ImageEntry(ZipArchive archive, string path)
        {
            var entry = Entry(archive, path);
            if (entry == null) throw new InvalidDataException("EPUB 中找不到图片。");
            return entry;
        }
        static ZipArchiveEntry Entry(ZipArchive archive, string path)
        {
            return archive.GetEntry(path) ?? archive.Entries.FirstOrDefault(x => x.FullName.Replace('\\','/') == path);
        }
        static XDocument Xml(ZipArchive zip, string path)
        {
            var entry = Entry(zip, path);
            if (entry == null) throw new InvalidDataException("EPUB 缺少 " + path + "。");
            using (var stream = entry.Open())
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 8000000
            })) return XDocument.Load(reader);
        }
        static IEnumerable<XElement> Descendants(XContainer document, string local)
        {
            return document.Descendants().Where(x => x.Name.LocalName == local);
        }
        static string Attribute(XElement element, string name) { return (string)element.Attribute(name) ?? ""; }
        static bool Has(XElement xml, string value) { return Attribute(xml, "properties").Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Contains(value); }
        static PageSide ReadSide(XElement item)
        {
            foreach (string side in new[] { "left", "right", "center" })
                if (Has(item, "page-spread-" + side) || Has(item, "rendition:page-spread-" + side))
                    return (PageSide)Enum.Parse(typeof(PageSide), side, true);
            return Has(item, "spread-none") ? PageSide.Center : PageSide.Auto;
        }
        static string Resolve(string from, string href)
        {
            var origin = new Uri("https://epub.invalid/");
            var baseUri = new Uri(origin, String.Join("/", from.Split('/').Select(Uri.EscapeDataString)));
            Uri result;
            if (String.IsNullOrWhiteSpace(href) || !Uri.TryCreate(baseUri, href, out result) ||
                result.Scheme != origin.Scheme || result.Host != origin.Host || result.Port != origin.Port)
                throw new InvalidDataException("EPUB 使用了无效的内部资源路径。");
            return Uri.UnescapeDataString(result.AbsolutePath.TrimStart('/'));
        }
        static bool WideViewport(string content)
        {
            double width = 0, height = 0;
            foreach (var part in content.Split(',', ';'))
            {
                var pair = part.Split('=');
                double number;
                if (pair.Length != 2 || !Double.TryParse(pair[1], NumberStyles.Any, CultureInfo.InvariantCulture, out number)) continue;
                if (pair[0].Trim() == "width") width = number;
                if (pair[0].Trim() == "height") height = number;
            }
            return height > 0 && width > height * 1.15;
        }
        // Read PNG and JPEG dimensions without extracting or decoding page images.
        static bool ImageIsWide(ZipArchiveEntry entry)
        {
            using (var input = new BinaryReader(entry.Open()))
            {
                try
                {
                    int a = input.ReadByte(), b = input.ReadByte();
                    if (a == 137 && b == 80)
                    {
                        if (input.ReadBytes(14).Length < 14) return false;
                        return BigEndian(input, 4) > 1.15 * BigEndian(input, 4);
                    }
                    if (a != 255 || b != 216) return false;
                    while (input.ReadByte() == 255)
                    {
                        int marker;
                        do { marker = input.ReadByte(); } while (marker == 255);
                        if (marker == 217 || marker == 218) return false;
                        int length = BigEndian(input, 2);
                        if (length < 2) return false;
                        if (marker >= 192 && marker <= 207 && marker != 196 && marker != 200 && marker != 204)
                        {
                            input.ReadByte(); int h = BigEndian(input, 2);
                            return h > 0 && BigEndian(input, 2) > h * 1.15;
                        }
                        if (input.ReadBytes(length - 2).Length < length - 2) return false;
                    }
                }
                catch (EndOfStreamException) { }
                return false;
            }
        }
        static int BigEndian(BinaryReader input, int size)
        {
            int n = 0;
            for (int i = 0; i < size; i++) n = (n << 8) | input.ReadByte();
            return n;
        }
    }
}
