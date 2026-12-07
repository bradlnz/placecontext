namespace PlaceContext.Application.ProjectData;

public static class PostgreSqlIdentifier
{
	public static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";
}
