using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace CampaignHangar
{
    /// <summary>
    /// Computes a *logical*, order-independent digest for an SC2Bank document.
    /// StarCraft II can reorder Section/Key XML elements without changing any
    /// saved campaign values. File SHA-256 remains mandatory for archival
    /// snapshots, but a changed file SHA alone is not a gameplay collision.
    /// This reader never modifies an SC2Bank.
    /// </summary>
    internal static class BankLogicalDigest
    {
        const long MaxXmlBytes = 64L * 1024 * 1024;

        static void Token(StringBuilder sb, string value)
        {
            if (value == null) value = "";
            sb.Append(value.Length).Append(':').Append(value);
        }

        static void WriteElement(StringBuilder sb, XmlElement element,int depth=0)
        {
            if(depth>64)throw new InvalidDataException("Bank XML exceeds safe nesting depth.");
            Token(sb, element.Name);
            var attrs = element.Attributes.Cast<XmlAttribute>()
                .OrderBy(x => x.Name, StringComparer.Ordinal).ToArray();
            Token(sb, attrs.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (XmlAttribute attr in attrs)
            {
                Token(sb, attr.Name);
                Token(sb, attr.Value);
            }

            var children = element.ChildNodes.OfType<XmlElement>().ToList();
            if (element.Name == "Bank")
            {
                // Signature is a serialization/validation envelope, not a
                // campaign state Key. Preserve it in byte-exact backups but
                // exclude it from the logical progress fingerprint.
                if (children.Any(x => x.Name != "Section" && x.Name != "Signature"))
                    throw new InvalidDataException("Unknown root Bank element.");
                if (children.Count(x => x.Name == "Signature") > 1)
                    throw new InvalidDataException("Duplicate Bank signature elements.");
                children = children.Where(x => x.Name == "Section")
                    .OrderBy(x => x.GetAttribute("name"), StringComparer.Ordinal).ToList();
                if (children.Any(x => !x.HasAttribute("name")) ||
                    children.Select(x => x.GetAttribute("name"))
                        .Distinct(StringComparer.Ordinal).Count() != children.Count)
                    throw new InvalidDataException("Duplicate or unnamed Bank sections.");
            }
            else if (element.Name == "Section")
            {
                if (children.Any(x => x.Name != "Key"))
                    throw new InvalidDataException("Unexpected Bank section content.");
                children = children.OrderBy(x => x.GetAttribute("name"), StringComparer.Ordinal).ToList();
                if (children.Any(x => !x.HasAttribute("name")) ||
                    children.Select(x => x.GetAttribute("name"))
                        .Distinct(StringComparer.Ordinal).Count() != children.Count)
                    throw new InvalidDataException("Duplicate or unnamed Bank keys.");
            }
            Token(sb, children.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (XmlElement child in children) WriteElement(sb, child,depth+1);

            // Preserve data-bearing text, including all spaces and line breaks.
            // Whitespace-only indentation outside values is ignored by the XML
            // reader; any mixed-content text is retained exactly.
            var content = element.ChildNodes.Cast<XmlNode>()
                .Where(x => x.NodeType == XmlNodeType.Text ||
                    x.NodeType == XmlNodeType.CDATA)
                .Select(x => x.Value ?? "").ToArray();
            Token(sb, content.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (string value in content) Token(sb, value);
        }

        public static string Compute(string path)
        {
            if (!BankPlacement.BankFileExists(path) || new FileInfo(Data.IoPath(path)).Length > MaxXmlBytes)
                throw new InvalidDataException("Invalid or oversized SC2Bank.");
            var settings = new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                IgnoreComments = true, IgnoreWhitespace = true,
                MaxCharactersInDocument = MaxXmlBytes
            };
            var doc = new XmlDocument { XmlResolver = null, PreserveWhitespace = false };
            using (var file = new FileStream(Data.IoPath(path), FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = XmlReader.Create(file, settings))
                doc.Load(reader);
            if (doc.DocumentElement == null || doc.DocumentElement.Name != "Bank")
                throw new InvalidDataException("Not an SC2Bank XML document.");
            var canonical = new StringBuilder();
            WriteElement(canonical, doc.DocumentElement);
            using (SHA256 sha = SHA256.Create())
            {
                byte[] bytes = Encoding.UTF8.GetBytes(canonical.ToString());
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "")
                    .ToLowerInvariant();
            }
        }

        // Corrupt/non-XML Banks still receive a raw-SHA pin. A reserialized
        // Bank is accepted only when BOTH XML files parse unambiguously.
        public static string TryCompute(string path)
        {
            try { return Compute(path); }
            catch (XmlException) { return null; }
            catch (InvalidDataException) { return null; }
        }
    }
}
