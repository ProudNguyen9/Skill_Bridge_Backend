using System.Text;
using DNTU.SkillBridge.Application.SePay;
using DNTU.SkillBridge.Domain.Payments;
using DNTU.SkillBridge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DNTU.SkillBridge.Infrastructure.Repositories;

/// <summary>EF Core implementation of the SePay data operations.</summary>
public sealed class SePayRepository(AppDbContext dbContext) : ISePayRepository
{
    private const string PlainAccountPrefix = "SBPLAIN:";

    public Task<FundingOrder?> FindFundingOrderAsync(Guid fundingOrderId, CancellationToken cancellationToken) =>
        dbContext.FundingOrders.AsNoTracking().SingleOrDefaultAsync(item => item.Id == fundingOrderId, cancellationToken);

    public Task<FundingOrder?> FindFundingOrderTrackedAsync(Guid fundingOrderId, CancellationToken cancellationToken) =>
        dbContext.FundingOrders.AsTracking().SingleOrDefaultAsync(item => item.Id == fundingOrderId, cancellationToken);

    public Task<bool> ProjectBelongsToUserAsync(Guid projectId, Guid companyUserId, CancellationToken cancellationToken) =>
        dbContext.Projects.AnyAsync(project => project.Id == projectId && project.Company.Members.Any(member => member.UserId == companyUserId), cancellationToken);

    public Task<bool> HasIpnEventAsync(string eventId, string transactionId, CancellationToken cancellationToken) =>
        dbContext.SePayIpnEvents.AnyAsync(item => item.ProviderEventId == eventId || item.ProviderTransactionId == transactionId, cancellationToken);

    public Task<FundingOrder?> FindFundingOrderByInvoiceAsync(string invoiceCode, CancellationToken cancellationToken) =>
        dbContext.FundingOrders.AsTracking().SingleOrDefaultAsync(item => item.InvoiceCode == invoiceCode, cancellationToken);

    public async Task<IReadOnlyList<FundingOrder>> ListPendingFundingOrdersAsync(CancellationToken cancellationToken) =>
        await dbContext.FundingOrders.AsTracking()
            .Where(item => item.Status == FundingOrderStatus.PENDING_PAYMENT)
            .OrderByDescending(item => item.CreatedAt)
            .Take(100)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<FundingOrder>> ListProjectFundingOrdersAsync(Guid projectId, CancellationToken cancellationToken) =>
        await dbContext.FundingOrders.AsNoTracking()
            .Where(item => item.ProjectId == projectId)
            .OrderByDescending(item => item.CreatedAt)
            .Take(50)
            .ToListAsync(cancellationToken);

    public void AddFundingOrder(FundingOrder order) => dbContext.FundingOrders.Add(order);

    public Task<ProjectFunding?> FindProjectFundingAsync(Guid projectId, CancellationToken cancellationToken) =>
        dbContext.ProjectFundings.AsTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId, cancellationToken);

    public void AddProjectFunding(ProjectFunding funding) => dbContext.ProjectFundings.Add(funding);

    public void AddSePayIpnEvent(SePayIpnEvent ipnEvent) => dbContext.SePayIpnEvents.Add(ipnEvent);

    public void AddPaymentTransaction(PaymentTransaction transaction) => dbContext.PaymentTransactions.Add(transaction);

    public void AddDisbursement(Disbursement disbursement) => dbContext.Disbursements.Add(disbursement);

    public Task<bool> StudentExistsAsync(Guid studentId, CancellationToken cancellationToken) =>
        dbContext.StudentProfiles.AsNoTracking().AnyAsync(s => s.Id == studentId, cancellationToken);

    public async Task<(string ProjectTitle, IReadOnlyCollection<Guid> CompanyUserIds)?> GetProjectFundingNotificationScopeAsync(
        Guid projectId, CancellationToken cancellationToken)
    {
        var project = await dbContext.Projects.AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => new { p.Title, p.CompanyId })
            .SingleOrDefaultAsync(cancellationToken);
        if (project is null) return null;

        var companyUserIds = await dbContext.CompanyMembers.AsNoTracking()
            .Where(m => m.CompanyId == project.CompanyId)
            .Select(m => m.UserId)
            .Distinct()
            .ToListAsync(cancellationToken);

        return (project.Title, companyUserIds);
    }

    public async Task<SePayProjectInfoRow?> GetProjectInfoAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var row = await dbContext.Projects.AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => new { p.Id, p.Title, p.AllowanceAmount, p.AllowanceCurrency })
            .SingleOrDefaultAsync(cancellationToken);
        return row is null
            ? null
            : new SePayProjectInfoRow(row.Id, row.Title, row.AllowanceAmount ?? 0, string.IsNullOrWhiteSpace(row.AllowanceCurrency) ? "VND" : row.AllowanceCurrency!);
    }

    public async Task<IReadOnlyList<SePayDisbursementRow>> ListProjectDisbursementsAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var rows = await (from d in dbContext.Disbursements.AsNoTracking()
                          join p in dbContext.Projects.AsNoTracking() on d.ProjectId equals p.Id
                          join s in dbContext.StudentProfiles.AsNoTracking() on d.StudentId equals s.Id
                          join u in dbContext.Users.AsNoTracking() on s.UserId equals u.Id
                          where d.ProjectId == projectId
                          orderby d.CreatedAt descending
                          select new { d, p.Title, s.UserId, u.DisplayName, s.StudentCode, s.Id })
            .Take(50)
            .ToListAsync(cancellationToken);

        if (rows.Count == 0) return [];

        var studentIds = rows.Select(r => r.Id).Distinct().ToList();
        var accounts = await dbContext.StudentPayoutAccounts.AsNoTracking()
            .Where(a => studentIds.Contains(a.StudentId) && a.IsDefault)
            .ToListAsync(cancellationToken);
        var accountByStudent = accounts
            .GroupBy(a => a.StudentId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CreatedAt).First());

        return rows.Select(r =>
        {
            accountByStudent.TryGetValue(r.Id, out var acc);
            return new SePayDisbursementRow(
                r.d,
                r.Title,
                r.UserId,
                r.DisplayName,
                r.StudentCode ?? "SV-DNTU",
                acc?.BankCode,
                DecodeAccountNumber(acc?.AccountNumberCiphertext),
                acc?.AccountHolderName);
        }).ToList();
    }

    public async Task<SePayDisbursementRow?> FindDisbursementRowTrackedAsync(Guid disbursementId, CancellationToken cancellationToken)
    {
        var disbursement = await dbContext.Disbursements.AsTracking()
            .SingleOrDefaultAsync(d => d.Id == disbursementId, cancellationToken);
        if (disbursement is null) return null;

        var meta = await (from p in dbContext.Projects.AsNoTracking()
                          join s in dbContext.StudentProfiles.AsNoTracking() on disbursement.StudentId equals s.Id
                          join u in dbContext.Users.AsNoTracking() on s.UserId equals u.Id
                          where p.Id == disbursement.ProjectId
                          select new { p.Title, s.UserId, u.DisplayName, s.StudentCode })
            .SingleOrDefaultAsync(cancellationToken);
        if (meta is null) return null;

        var acc = await dbContext.StudentPayoutAccounts.AsNoTracking()
            .Where(a => a.StudentId == disbursement.StudentId && a.IsDefault)
            .OrderByDescending(a => a.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        return new SePayDisbursementRow(
            disbursement,
            meta.Title,
            meta.UserId,
            meta.DisplayName,
            meta.StudentCode ?? "SV-DNTU",
            acc?.BankCode,
            DecodeAccountNumber(acc?.AccountNumberCiphertext),
            acc?.AccountHolderName);
    }

    public async Task<IReadOnlyList<SePayDisbursementRow>> ListOpenDisbursementsTrackedAsync(CancellationToken cancellationToken)
    {
        var list = await dbContext.Disbursements.AsTracking()
            .Where(d => d.Status == DisbursementStatus.ELIGIBLE || d.Status == DisbursementStatus.PROCESSING)
            .OrderByDescending(d => d.CreatedAt)
            .Take(100)
            .ToListAsync(cancellationToken);
        if (list.Count == 0) return [];

        var projectIds = list.Select(d => d.ProjectId).Distinct().ToList();
        var studentIds = list.Select(d => d.StudentId).Distinct().ToList();

        var projects = await dbContext.Projects.AsNoTracking()
            .Where(p => projectIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Title, cancellationToken);
        var students = await (from s in dbContext.StudentProfiles.AsNoTracking()
                              join u in dbContext.Users.AsNoTracking() on s.UserId equals u.Id
                              where studentIds.Contains(s.Id)
                              select new { s.Id, s.UserId, u.DisplayName, s.StudentCode })
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        var accounts = await dbContext.StudentPayoutAccounts.AsNoTracking()
            .Where(a => studentIds.Contains(a.StudentId) && a.IsDefault)
            .ToListAsync(cancellationToken);
        var accountByStudent = accounts
            .GroupBy(a => a.StudentId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CreatedAt).First());

        var rows = new List<SePayDisbursementRow>(list.Count);
        foreach (var d in list)
        {
            if (!projects.TryGetValue(d.ProjectId, out var title) || !students.TryGetValue(d.StudentId, out var st))
                continue;
            accountByStudent.TryGetValue(d.StudentId, out var acc);
            rows.Add(new SePayDisbursementRow(
                d,
                title,
                st.UserId,
                st.DisplayName,
                st.StudentCode ?? "SV-DNTU",
                acc?.BankCode,
                DecodeAccountNumber(acc?.AccountNumberCiphertext),
                acc?.AccountHolderName));
        }
        return rows;
    }

    public async Task<IReadOnlyList<SePayStudentCandidateRow>> ListProjectStudentCandidatesAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var activeStudentIds = await dbContext.ProjectMembers.AsNoTracking()
            .Where(pm => pm.ProjectId == projectId && pm.IsActive)
            .Select(pm => pm.StudentId)
            .Distinct()
            .ToListAsync(cancellationToken);

        List<Guid> candidateIds = activeStudentIds;
        if (candidateIds.Count == 0)
        {
            // Fallback to students who applied to this project, or seeded DNTU students so Company can always issue disbursements
            var applicantIds = await (from app in dbContext.Applications.AsNoTracking()
                                      join am in dbContext.ApplicationMembers.AsNoTracking() on app.Id equals am.ApplicationId
                                      where app.ProjectId == projectId
                                      select am.StudentId)
                .Distinct()
                .ToListAsync(cancellationToken);
            candidateIds = applicantIds;
        }

        var studentQuery = dbContext.StudentProfiles.AsNoTracking();
        if (candidateIds.Count > 0)
        {
            studentQuery = studentQuery.Where(s => candidateIds.Contains(s.Id));
        }

        var students = await (from s in studentQuery
                              join u in dbContext.Users.AsNoTracking() on s.UserId equals u.Id
                              orderby s.StudentCode descending, u.DisplayName
                              select new { s.Id, u.DisplayName, s.StudentCode, u.Email })
            .Take(15)
            .ToListAsync(cancellationToken);

        var ids = students.Select(s => s.Id).ToList();
        var accounts = await dbContext.StudentPayoutAccounts.AsNoTracking()
            .Where(a => ids.Contains(a.StudentId) && a.IsDefault)
            .ToListAsync(cancellationToken);
        var accMap = accounts
            .GroupBy(a => a.StudentId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CreatedAt).First());

        return students.Select(s =>
        {
            accMap.TryGetValue(s.Id, out var acc);
            return new SePayStudentCandidateRow(
                s.Id,
                s.DisplayName,
                s.StudentCode ?? "SV-DNTU",
                s.Email ?? string.Empty,
                acc?.BankCode,
                acc?.AccountNumberLast4,
                acc?.AccountHolderName);
        }).ToList();
    }

    public Task<Guid?> FindStudentIdByUserIdAsync(Guid userId, CancellationToken cancellationToken) =>
        dbContext.StudentProfiles.AsNoTracking()
            .Where(s => s.UserId == userId)
            .Select(s => (Guid?)s.Id)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<(string BankCode, string AccountNumberPlain, string AccountNumberLast4, string AccountHolderName)?> GetStudentDefaultPayoutAccountAsync(
        Guid studentId, CancellationToken cancellationToken)
    {
        var acc = await dbContext.StudentPayoutAccounts.AsNoTracking()
            .Where(a => a.StudentId == studentId && a.IsDefault)
            .OrderByDescending(a => a.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (acc is null) return null;
        var plain = DecodeAccountNumber(acc.AccountNumberCiphertext) ?? $"****{acc.AccountNumberLast4}";
        return (acc.BankCode, plain, acc.AccountNumberLast4, acc.AccountHolderName);
    }

    public async Task UpsertStudentDefaultPayoutAccountAsync(
        Guid studentId, string bankCode, string accountNumberPlain, string accountHolderName, CancellationToken cancellationToken)
    {
        var existing = await dbContext.StudentPayoutAccounts.AsTracking()
            .Where(a => a.StudentId == studentId)
            .ToListAsync(cancellationToken);
        if (existing.Count > 0)
        {
            dbContext.StudentPayoutAccounts.RemoveRange(existing);
        }

        var cleanNum = accountNumberPlain.Trim().Replace(" ", "");
        var last4 = cleanNum.Length >= 4 ? cleanNum[^4..] : cleanNum.PadLeft(4, '0');
        var encoded = PlainAccountPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(cleanNum));

        dbContext.StudentPayoutAccounts.Add(new StudentPayoutAccount(
            studentId,
            bankCode.Trim(),
            accountHolderName.Trim(),
            encoded,
            last4,
            isDefault: true));
    }

    public async Task<IReadOnlyList<SePayDisbursementRow>> ListStudentDisbursementsAsync(
        Guid studentId, CancellationToken cancellationToken)
    {
        var rows = await (from d in dbContext.Disbursements.AsNoTracking()
                          join p in dbContext.Projects.AsNoTracking() on d.ProjectId equals p.Id
                          join s in dbContext.StudentProfiles.AsNoTracking() on d.StudentId equals s.Id
                          join u in dbContext.Users.AsNoTracking() on s.UserId equals u.Id
                          where d.StudentId == studentId
                          orderby d.CreatedAt descending
                          select new { d, p.Title, s.UserId, u.DisplayName, s.StudentCode })
            .Take(50)
            .ToListAsync(cancellationToken);

        if (rows.Count == 0) return [];

        var acc = await dbContext.StudentPayoutAccounts.AsNoTracking()
            .Where(a => a.StudentId == studentId && a.IsDefault)
            .OrderByDescending(a => a.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        return rows.Select(r => new SePayDisbursementRow(
            r.d,
            r.Title,
            r.UserId,
            r.DisplayName,
            r.StudentCode ?? "SV-DNTU",
            acc?.BankCode,
            DecodeAccountNumber(acc?.AccountNumberCiphertext),
            acc?.AccountHolderName)).ToList();
    }

    private static string? DecodeAccountNumber(string? ciphertext)
    {
        if (string.IsNullOrWhiteSpace(ciphertext)) return null;
        if (ciphertext.StartsWith(PlainAccountPrefix, StringComparison.Ordinal))
        {
            try
            {
                var raw = Convert.FromBase64String(ciphertext[PlainAccountPrefix.Length..]);
                return Encoding.UTF8.GetString(raw);
            }
            catch
            {
                return null;
            }
        }
        return null;
    }
}
