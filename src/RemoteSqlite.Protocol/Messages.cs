using System.Data;
using System.Text.Json.Serialization;

namespace RemoteSqlite.Protocol;

public enum ExecutionKind
{
    NonQuery,
    Scalar,
    Reader
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(OpenSessionRequest), MessageTypes.OpenSession)]
[JsonDerivedType(typeof(OpenSessionResponse), MessageTypes.OpenSessionResponse)]
[JsonDerivedType(typeof(ExecuteRequest), MessageTypes.Execute)]
[JsonDerivedType(typeof(NonQueryResponse), MessageTypes.NonQueryResponse)]
[JsonDerivedType(typeof(ScalarResponse), MessageTypes.ScalarResponse)]
[JsonDerivedType(typeof(SchemaResponse), MessageTypes.SchemaResponse)]
[JsonDerivedType(typeof(RowBlockResponse), MessageTypes.RowBlockResponse)]
[JsonDerivedType(typeof(EndOfDataResponse), MessageTypes.EndOfDataResponse)]
[JsonDerivedType(typeof(BeginTransactionRequest), MessageTypes.BeginTransaction)]
[JsonDerivedType(typeof(TransactionStartedResponse), MessageTypes.TransactionStartedResponse)]
[JsonDerivedType(typeof(CommitTransactionRequest), MessageTypes.CommitTransaction)]
[JsonDerivedType(typeof(RollbackTransactionRequest), MessageTypes.RollbackTransaction)]
[JsonDerivedType(typeof(CloseSessionRequest), MessageTypes.CloseSession)]
[JsonDerivedType(typeof(OkResponse), MessageTypes.OkResponse)]
[JsonDerivedType(typeof(ErrorResponse), MessageTypes.ErrorResponse)]
public abstract class ProtocolMessage
{
    [JsonPropertyName("version")]
    public int Version { get; set; } = ProtocolConstants.CurrentVersion;

    [JsonPropertyName("requestId")]
    public string RequestId { get; set; } = string.Empty;
}

public sealed class OpenSessionRequest : ProtocolMessage
{
    public string Database { get; set; } = string.Empty;
    public string? User { get; set; }
    public string? Password { get; set; }
    public string? Token { get; set; }
}

public sealed class OpenSessionResponse : ProtocolMessage
{
    public string ServerVersion { get; set; } = "1.0";
}

public sealed class ParameterData
{
    public string Name { get; set; } = string.Empty;
    public ValueData Value { get; set; } = ValueData.Null;
    public string? DbType { get; set; }
}

public sealed class ExecuteRequest : ProtocolMessage
{
    public string Sql { get; set; } = string.Empty;
    public ExecutionKind ExecutionKind { get; set; }
    public string? TransactionId { get; set; }
    public List<ParameterData> Parameters { get; set; } = new();
}

public sealed class NonQueryResponse : ProtocolMessage
{
    public int AffectedRows { get; set; }
}

public sealed class ScalarResponse : ProtocolMessage
{
    public ValueData Value { get; set; } = ValueData.Null;
}

public sealed class ColumnInfo
{
    public string Name { get; set; } = string.Empty;
    public string DataTypeName { get; set; } = string.Empty;
    public string ClrTypeName { get; set; } = string.Empty;
}

public sealed class SchemaResponse : ProtocolMessage
{
    public List<ColumnInfo> Columns { get; set; } = new();
}

public sealed class RowBlockResponse : ProtocolMessage
{
    public List<List<ValueData>> Rows { get; set; } = new();
}

public sealed class EndOfDataResponse : ProtocolMessage
{
    public int RowCount { get; set; }
}

public sealed class BeginTransactionRequest : ProtocolMessage
{
    public IsolationLevel IsolationLevel { get; set; } = IsolationLevel.Serializable;
}

public sealed class TransactionStartedResponse : ProtocolMessage
{
    public string TransactionId { get; set; } = string.Empty;
}

public sealed class CommitTransactionRequest : ProtocolMessage
{
    public string TransactionId { get; set; } = string.Empty;
}

public sealed class RollbackTransactionRequest : ProtocolMessage
{
    public string TransactionId { get; set; } = string.Empty;
}

public sealed class CloseSessionRequest : ProtocolMessage
{
}

public sealed class OkResponse : ProtocolMessage
{
    public string? Message { get; set; }
}

public sealed class ErrorResponse : ProtocolMessage
{
    public string Message { get; set; } = string.Empty;
    public string? SqliteErrorCode { get; set; }
    public int NativeErrorCode { get; set; }
}
