using Microsoft.Data.SqlClient;

namespace AeroAuth.Api.Data;

public interface IDbConnectionFactory
{
    SqlConnection Create();
}

public class SqlConnectionFactory(string connectionString) : IDbConnectionFactory
{
    public SqlConnection Create() => new(connectionString);
}
