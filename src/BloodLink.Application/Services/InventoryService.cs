using BloodLink.Application.Abstractions;
using BloodLink.Application.Dtos;
using BloodLink.Application.Interfaces;
using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BloodLink.Application.Services;

public class InventoryService(IAppDbContext db, TimeProvider time) : IInventoryService
{
    public static readonly string[] Components = ["Whole blood", "Red cells", "Platelets", "Plasma"];

    private DateTime Now => time.GetLocalNow().DateTime;

    public async Task<InventoryOverviewDto> GetOverviewAsync(string hospitalUserId, CancellationToken ct = default)
    {
        var hospital = await GetHospitalAsync(hospitalUserId, ct);
        var batches = await db.Inventory.AsNoTracking().Where(i => i.HospitalId == hospital.Id && i.Units > 0)
            .OrderBy(i => i.ExpiresOn).ToListAsync(ct);
        var now = Now;

        var groups = Enum.GetValues<BloodGroup>()
            .Select(g =>
            {
                var units = batches.Where(b => b.BloodGroup == g && !b.IsExpired(now)).Sum(b => b.Units);
                return new GroupStockDto(g, units, units < BloodInventory.LowStockThreshold);
            }).ToList();

        var batchDtos = batches.Select(b => new BatchDto(b.Id, b.BatchNo, b.BloodGroup, b.Component, b.Units, b.CollectedOn, b.ExpiresOn,
            b.IsExpired(now) ? "Expired" : b.IsExpiringSoon(now) ? "Expiring" : "Available")).ToList();

        return new InventoryOverviewDto(groups, batchDtos,
            groups.Where(g => g.IsLow).Select(g => g.BloodGroup).ToList(),
            batches.Count(b => b.IsExpiringSoon(now)),
            batches.Count(b => b.IsExpired(now)));
    }

    public async Task<int> AddBatchAsync(string hospitalUserId, AddBatchDto dto, CancellationToken ct = default)
    {
        var hospital = await GetHospitalAsync(hospitalUserId, ct);
        if (!Components.Contains(dto.Component)) throw new BusinessRuleException("Unknown blood component.");
        if (dto.Units < 1) throw new BusinessRuleException("Units must be at least 1.");
        var collected = (dto.CollectedOn ?? Now).Date;
        if (collected > Now.Date) throw new BusinessRuleException("Collection date cannot be in the future.");

        var batchNo = string.IsNullOrWhiteSpace(dto.BatchNo) ? $"BL-{await db.Inventory.CountAsync(ct) + 2311}" : dto.BatchNo.Trim();
        if (await db.Inventory.AnyAsync(i => i.HospitalId == hospital.Id && i.BatchNo == batchNo, ct))
            throw new BusinessRuleException($"Batch {batchNo} already exists.");

        var batch = new BloodInventory
        {
            HospitalId = hospital.Id,
            BatchNo = batchNo,
            BloodGroup = dto.BloodGroup,
            Component = dto.Component,
            Units = dto.Units,
            CollectedOn = collected,
            ExpiresOn = collected.AddDays(BloodInventory.ShelfLifeDays(dto.Component))
        };
        db.Inventory.Add(batch);
        await db.SaveChangesAsync(ct);
        return batch.Id;
    }

    public async Task ConsumeAsync(string hospitalUserId, int batchId, int units, CancellationToken ct = default)
    {
        var batch = await GetBatchAsync(hospitalUserId, batchId, ct);
        if (batch.IsExpired(Now)) throw new BusinessRuleException("Expired batches cannot be issued.");
        try { batch.Consume(units); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException) { throw new BusinessRuleException(ex.Message); }
        await db.SaveChangesAsync(ct);
    }

    public async Task DiscardAsync(string hospitalUserId, int batchId, CancellationToken ct = default)
    {
        var batch = await GetBatchAsync(hospitalUserId, batchId, ct);
        batch.Units = 0;
        await db.SaveChangesAsync(ct);
    }

    private async Task<BloodInventory> GetBatchAsync(string hospitalUserId, int batchId, CancellationToken ct)
    {
        var hospital = await GetHospitalAsync(hospitalUserId, ct);
        return await db.Inventory.FirstOrDefaultAsync(i => i.Id == batchId && i.HospitalId == hospital.Id, ct)
               ?? throw new BusinessRuleException("Batch not found.");
    }

    private async Task<Hospital> GetHospitalAsync(string userId, CancellationToken ct) =>
        await db.Hospitals.FirstOrDefaultAsync(h => h.UserId == userId, ct)
        ?? throw new BusinessRuleException("Hospital profile not found.");
}
