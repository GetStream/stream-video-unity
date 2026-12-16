using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using StreamVideo.Core.Platform;

namespace StreamVideo.EditorTools.Ios
{
    internal enum IosAudioBackgroundModeResult
    {
        Unchanged,
        Updated,
        Failed
    }

    /// <summary>
    /// Adds <c>audio</c> to <c>UIBackgroundModes</c> without removing modes the app already declared.
    /// Does not add <c>voip</c>. A value that is not an array is left untouched.
    /// <see cref="IsEnabled"/> is the build opt-in (<see cref="BackgroundAudioOptIn.Define"/>).
    /// <see cref="TryEnsure"/> does not read it.
    /// </summary>
    internal static class IosAudioBackgroundMode
    {
        public static bool IsEnabled(IEnumerable<string> scriptingDefines)
        {
            if (scriptingDefines == null)
            {
                return false;
            }

            foreach (var define in scriptingDefines)
            {
                if (define != null && define.Trim() == BackgroundAudioOptIn.Define)
                {
                    return true;
                }
            }

            return false;
        }

        public static IosAudioBackgroundModeResult TryEnsure(string plistXml, out string updated)
        {
            updated = plistXml;
            if (string.IsNullOrWhiteSpace(plistXml) || !LooksLikeXml(plistXml))
            {
                return IosAudioBackgroundModeResult.Failed;
            }

            XDocument document;
            try
            {
                document = Load(plistXml);
            }
            catch (XmlException)
            {
                return IosAudioBackgroundModeResult.Failed;
            }

            var plist = document.Root;
            if (plist == null || plist.Name.LocalName != "plist")
            {
                return IosAudioBackgroundModeResult.Failed;
            }

            var dict = FirstElement(plist, "dict");
            if (dict == null)
            {
                return IosAudioBackgroundModeResult.Failed;
            }

            if (!TryFindValue(dict, BackgroundModesKey, out var value))
            {
                dict.Add(new XElement("key", BackgroundModesKey));
                dict.Add(new XElement("array", new XElement("string", AudioMode)));
                updated = Save(document);
                return IosAudioBackgroundModeResult.Updated;
            }

            if (value.Name.LocalName != "array")
            {
                return IosAudioBackgroundModeResult.Failed;
            }

            if (ArrayContains(value, AudioMode))
            {
                return IosAudioBackgroundModeResult.Unchanged;
            }

            value.Add(new XElement("string", AudioMode));
            updated = Save(document);
            return IosAudioBackgroundModeResult.Updated;
        }

        public static IosAudioBackgroundModeResult TryEnsureFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return IosAudioBackgroundModeResult.Failed;
            }

            string contents;
            try
            {
                contents = File.ReadAllText(path);
            }
            catch (Exception exception) when (IsIoFailure(exception))
            {
                return IosAudioBackgroundModeResult.Failed;
            }

            var result = TryEnsure(contents, out var updated);
            if (result != IosAudioBackgroundModeResult.Updated)
            {
                return result;
            }

            try
            {
                File.WriteAllText(path, updated);
            }
            catch (Exception exception) when (IsIoFailure(exception))
            {
                return IosAudioBackgroundModeResult.Failed;
            }

            return IosAudioBackgroundModeResult.Updated;
        }

        private const string BackgroundModesKey = "UIBackgroundModes";
        private const string AudioMode = "audio";

        private static bool LooksLikeXml(string plistXml)
        {
            var start = 0;
            if (plistXml.Length > 0 && plistXml[0] == '\uFEFF')
            {
                start = 1;
            }

            while (start < plistXml.Length && char.IsWhiteSpace(plistXml[start]))
            {
                start++;
            }

            return start < plistXml.Length && plistXml[start] == '<';
        }

        private static XDocument Load(string plistXml)
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null
            };
            using (var reader = XmlReader.Create(new StringReader(plistXml), settings))
            {
                return XDocument.Load(reader, LoadOptions.None);
            }
        }

        private static string Save(XDocument document)
        {
            if (document.Declaration == null)
            {
                document.Declaration = new XDeclaration("1.0", "UTF-8", null);
            }

            using (var stream = new MemoryStream())
            {
                var writerSettings = new XmlWriterSettings
                {
                    Encoding = new UTF8Encoding(false),
                    Indent = true,
                    OmitXmlDeclaration = false
                };
                using (var writer = XmlWriter.Create(stream, writerSettings))
                {
                    document.Save(writer);
                }

                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private static bool TryFindValue(XElement dict, string key, out XElement value)
        {
            XElement pendingKey = null;
            foreach (var element in dict.Elements())
            {
                if (element.Name.LocalName == "key")
                {
                    pendingKey = element;
                    continue;
                }

                if (pendingKey != null && pendingKey.Value.Trim() == key)
                {
                    value = element;
                    return true;
                }

                pendingKey = null;
            }

            value = null;
            return false;
        }

        private static XElement FirstElement(XElement parent, string name)
        {
            foreach (var element in parent.Elements())
            {
                if (element.Name.LocalName == name)
                {
                    return element;
                }
            }

            return null;
        }

        private static bool ArrayContains(XElement array, string entry)
        {
            foreach (var element in array.Elements())
            {
                if (element.Name.LocalName == "string" && element.Value.Trim() == entry)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsIoFailure(Exception exception)
            => exception is IOException || exception is UnauthorizedAccessException;
    }
}
