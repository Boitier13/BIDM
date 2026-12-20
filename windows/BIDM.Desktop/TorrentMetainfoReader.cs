using System.Globalization;
using System.Text;

namespace BDM.Desktop;

public sealed record TorrentFileDescriptor(int Index, string RelativePath, long Length);

/// <summary>Reads the v1 multi-file list for a safe, read-only selection preview.</summary>
public static class TorrentMetainfoReader
{
    private const int MaximumDepth = 64;
    private const int MaximumNodes = 50_000;
    private const int MaximumFiles = 10_000;

    public static IReadOnlyList<TorrentFileDescriptor> ReadMultiFileEntries(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) throw new InvalidDataException("Les métadonnées torrent sont vides.");
        var reader = new BencodeReader(data.ToArray());
        var root = reader.ReadDocument();
        if (root is not Dictionary<string, object?> document ||
            !document.TryGetValue("info", out var infoValue) ||
            infoValue is not Dictionary<string, object?> info)
            throw new InvalidDataException("Le fichier ne contient pas de métadonnées torrent valides.");

        if (!info.TryGetValue("files", out var filesValue)) return Array.Empty<TorrentFileDescriptor>();
        if (filesValue is not List<object?> files || files.Count > MaximumFiles)
            throw new InvalidDataException("La liste des fichiers torrent est invalide ou trop volumineuse.");

        var rootName = info.TryGetValue("name", out var nameValue) && nameValue is byte[] nameBytes
            ? CleanText(Encoding.UTF8.GetString(nameBytes))
            : "Torrent";
        if (string.IsNullOrWhiteSpace(rootName)) rootName = "Torrent";

        var result = new List<TorrentFileDescriptor>(files.Count);
        long totalBytes = 0;
        for (var index = 0; index < files.Count; index++)
        {
            if (files[index] is not Dictionary<string, object?> entry ||
                !entry.TryGetValue("length", out var lengthValue) || lengthValue is not long length || length < 0 ||
                !entry.TryGetValue("path", out var pathValue) || pathValue is not List<object?> pathParts || pathParts.Count == 0)
                throw new InvalidDataException($"Les métadonnées du fichier torrent numéro {index + 1} sont invalides.");

            var components = new List<string>(pathParts.Count);
            foreach (var part in pathParts)
            {
                if (part is not byte[] componentBytes)
                    throw new InvalidDataException($"Le chemin du fichier torrent numéro {index + 1} est invalide.");
                var component = CleanText(Encoding.UTF8.GetString(componentBytes)).Replace('/', '／').Replace('\\', '＼');
                if (string.IsNullOrWhiteSpace(component)) component = "(nom vide)";
                components.Add(component);
            }

            try { totalBytes = checked(totalBytes + length); }
            catch (OverflowException exception) { throw new InvalidDataException("La taille totale des fichiers torrent dépasse la limite prise en charge.", exception); }
            result.Add(new TorrentFileDescriptor(index + 1, $"{rootName}/{string.Join('/', components)}", length));
        }

        _ = totalBytes; // Overflow validation also protects the UI's aggregate-size calculation.
        return result;
    }

    private static string CleanText(string value)
    {
        var clean = new string(value.Where(character => !char.IsControl(character)).ToArray()).Trim();
        return clean.Length <= 2_048 ? clean : clean[..2_048];
    }

    private sealed class BencodeReader(byte[] data)
    {
        private int _position;
        private int _nodes;

        public object? ReadDocument()
        {
            var value = ReadValue(0);
            if (_position != data.Length) throw new InvalidDataException("Les métadonnées torrent contiennent des données superflues.");
            return value;
        }

        private object? ReadValue(int depth)
        {
            if (depth > MaximumDepth || ++_nodes > MaximumNodes || _position >= data.Length)
                throw new InvalidDataException("Les métadonnées torrent sont trop complexes ou tronquées.");

            return data[_position] switch
            {
                (byte)'i' => ReadInteger(),
                (byte)'l' => ReadList(depth),
                (byte)'d' => ReadDictionary(depth),
                >= (byte)'0' and <= (byte)'9' => ReadByteString(),
                _ => throw new InvalidDataException("Le codage des métadonnées torrent n’est pas reconnu."),
            };
        }

        private long ReadInteger()
        {
            _position++;
            var end = Array.IndexOf(data, (byte)'e', _position);
            if (end < 0) throw new InvalidDataException("Un nombre des métadonnées torrent n’est pas terminé.");
            var text = Encoding.ASCII.GetString(data, _position, end - _position);
            if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
                throw new InvalidDataException("Un nombre des métadonnées torrent est invalide.");
            _position = end + 1;
            return value;
        }

        private List<object?> ReadList(int depth)
        {
            _position++;
            var values = new List<object?>();
            while (_position < data.Length && data[_position] != (byte)'e')
            {
                if (values.Count >= MaximumNodes) throw new InvalidDataException("Une liste torrent est trop volumineuse.");
                values.Add(ReadValue(depth + 1));
            }
            if (_position >= data.Length) throw new InvalidDataException("Une liste torrent n’est pas terminée.");
            _position++;
            return values;
        }

        private Dictionary<string, object?> ReadDictionary(int depth)
        {
            _position++;
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            while (_position < data.Length && data[_position] != (byte)'e')
            {
                if (data[_position] < (byte)'0' || data[_position] > (byte)'9')
                    throw new InvalidDataException("Une clé du dictionnaire torrent est invalide.");
                var key = Encoding.ASCII.GetString(ReadByteString());
                if (!values.TryAdd(key, ReadValue(depth + 1)))
                    throw new InvalidDataException("Le dictionnaire torrent contient une clé en double.");
            }
            if (_position >= data.Length) throw new InvalidDataException("Un dictionnaire torrent n’est pas terminé.");
            _position++;
            return values;
        }

        private byte[] ReadByteString()
        {
            var colon = Array.IndexOf(data, (byte)':', _position);
            if (colon < 0) throw new InvalidDataException("Une chaîne torrent n’a pas de séparateur de longueur.");
            var lengthText = Encoding.ASCII.GetString(data, _position, colon - _position);
            if (!int.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length < 0)
                throw new InvalidDataException("La longueur d’une chaîne torrent est invalide.");
            var start = colon + 1;
            if (length > data.Length - start) throw new InvalidDataException("Une chaîne torrent est tronquée.");
            var value = data.AsSpan(start, length).ToArray();
            _position = start + length;
            return value;
        }
    }
}
