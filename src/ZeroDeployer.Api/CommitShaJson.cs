using System.Text.Json;
using System.Text.Json.Serialization;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Api;

/// <summary>En la API un commit es un texto, no un objeto.</summary>
public class CommitShaJson : JsonConverter<CommitSha>
{
    public override CommitSha Read(ref Utf8JsonReader lector, Type tipo, JsonSerializerOptions opciones) => CommitSha.Crear(lector.GetString());
    public override void Write(Utf8JsonWriter escritor, CommitSha sha, JsonSerializerOptions opciones) => escritor.WriteStringValue(sha.Valor);
}
