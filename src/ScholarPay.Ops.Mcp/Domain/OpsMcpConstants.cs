namespace ScholarPay.Ops.Mcp.Domain;

public static class OpsMcpConstants
{
	public const string McpHttpEndpointPath = "/mcp";
	public const string StdioArgFlag = "--stdio";

	public const int DefaultQueryLimit = 20;
	public const int MinQueryLimit = 1;
	public const int MaxQueryLimit = 50;
	public const int MinReasonCodeLength = 2;
	public const int MaxReasonCodeLength = 64;
	public const int MaxNotesLength = 500;
}
