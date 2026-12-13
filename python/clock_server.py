"""Fixed local-only MCP server. No paths or commands are accepted."""
from datetime import datetime
from mcp.server.fastmcp import FastMCP
from mcp.types import ToolAnnotations

server = FastMCP("shuangling-clock", log_level="ERROR")


@server.tool(annotations=ToolAnnotations(readOnlyHint=True, destructiveHint=False, openWorldHint=False))
def local_time() -> str:
    """Return the local weekday, date, time and UTC offset."""
    return datetime.now().astimezone().strftime("%A %Y-%m-%d %H:%M:%S %z")


if __name__ == "__main__":
    server.run(transport="stdio")
