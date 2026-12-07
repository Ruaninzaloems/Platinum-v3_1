using Microsoft.AspNetCore.Mvc;
using Dapper;
using AssetManagement.Data;

namespace AssetManagement.Controllers;

[ApiController]
[Route("api/asset-sub-category-group-links")]
public class AssetSubCategoryGroupLinkController : ControllerBase
{
    private readonly DbConnectionFactory _db;

    public AssetSubCategoryGroupLinkController(DbConnectionFactory db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var items = await conn.QueryAsync<dynamic>(@"
            SELECT ""Link_ID""                    AS ""linkId"",
                   ""Asset_SubCategory_ID""       AS ""assetSubCategoryId"",
                   ""Asset_SubCategory_Group_ID"" AS ""assetSubCategoryGroupId"",
                   ""DateCaptured""               AS ""dateCaptured""
            FROM ""Const_Asset_SubCategory_Group_Link""
            ORDER BY ""Link_ID""");
        return Ok(items);
    }

    [HttpGet("by-subcategory/{subcategoryId:int}")]
    public async Task<IActionResult> GetBySubCategory(int subcategoryId)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var item = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT ""Link_ID""                    AS ""linkId"",
                   ""Asset_SubCategory_ID""       AS ""assetSubCategoryId"",
                   ""Asset_SubCategory_Group_ID"" AS ""assetSubCategoryGroupId""
            FROM ""Const_Asset_SubCategory_Group_Link""
            WHERE ""Asset_SubCategory_ID"" = @subcategoryId",
            new { subcategoryId });
        return item is null
            ? NotFound(new { error = "No group link found for this sub-category" })
            : Ok(item);
    }

    [HttpPost]
    public async Task<IActionResult> Upsert([FromBody] SubCategoryGroupLinkDto dto)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        await conn.ExecuteAsync(
            @"DELETE FROM ""Const_Asset_SubCategory_Group_Link"" WHERE ""Asset_SubCategory_ID"" = @SubCategoryId",
            dto);
        var id = await conn.QuerySingleAsync<int>(@"
            INSERT INTO ""Const_Asset_SubCategory_Group_Link""
                (""Asset_SubCategory_ID"", ""Asset_SubCategory_Group_ID"", ""DateCaptured"", ""Capturer_ID"")
            VALUES (@SubCategoryId, @GroupId, NOW(), 1)
            RETURNING ""Link_ID""",
            dto);
        return Ok(new { linkId = id });
    }

    [HttpDelete("by-subcategory/{subcategoryId:int}")]
    public async Task<IActionResult> DeleteBySubCategory(int subcategoryId)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var rows = await conn.ExecuteAsync(
            @"DELETE FROM ""Const_Asset_SubCategory_Group_Link"" WHERE ""Asset_SubCategory_ID"" = @subcategoryId",
            new { subcategoryId });
        return rows == 0
            ? NotFound(new { error = "No link found for this sub-category" })
            : Ok(new { success = 1 });
    }
}

public class SubCategoryGroupLinkDto
{
    public int SubCategoryId { get; set; }
    public int GroupId { get; set; }
}
