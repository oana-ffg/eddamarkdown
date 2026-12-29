using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace EddaMarkdown.Online;

/// <summary>JSON the way the services on the other side read and write it.</summary>
internal static class Json
{
    /// <exception cref="SerializationException">This is something else.</exception>
    public static T Read<T>(byte[] json)
        where T : class
    {
        using var stream = new MemoryStream(json);
        return (T?)new DataContractJsonSerializer(typeof(T)).ReadObject(stream) ?? throw new SerializationException("There is only null.");
    }

    public static byte[] Write<T>(T value)
    {
        using var stream = new MemoryStream();
        new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value);
        return stream.ToArray();
    }
}
