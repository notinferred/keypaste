using System.Xml;

namespace Keypaste.Model;

/// <summary>The characters a plain text field can keep in the vault's XML.</summary>
internal static class StoredText
{
    /// <summary>Why a text holding a character the vault's format can't keep isn't taken, completing a sentence that names it.</summary>
    internal const string Unstorable = "holds a character keypaste can't store";

    /// <summary>Whether all of the text survives XML storage, including complete surrogate pairs.</summary>
    internal static bool CanHold(string? text)
    {
        if (text is null)
        {
            return true;
        }

        for (var i = 0; i < text.Length; i++)
        {
            if (XmlConvert.IsXmlChar(text[i]))
            {
                continue;
            }

            if (!char.IsSurrogatePair(text, i))
            {
                return false;
            }

            i++;
        }

        return true;
    }
}
