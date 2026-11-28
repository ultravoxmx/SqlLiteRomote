namespace RemoteSqlite.Protocol;

public static class MessageTypes
{
    public const string OpenSession = "open_session";
    public const string OpenSessionResponse = "open_session_response";
    public const string Execute = "execute";
    public const string NonQueryResponse = "non_query_response";
    public const string ScalarResponse = "scalar_response";
    public const string SchemaResponse = "schema_response";
    public const string RowBlockResponse = "row_block_response";
    public const string EndOfDataResponse = "end_of_data_response";
    public const string BeginTransaction = "begin_transaction";
    public const string TransactionStartedResponse = "transaction_started_response";
    public const string CommitTransaction = "commit_transaction";
    public const string RollbackTransaction = "rollback_transaction";
    public const string CloseSession = "close_session";
    public const string OkResponse = "ok_response";
    public const string ErrorResponse = "error_response";
}
