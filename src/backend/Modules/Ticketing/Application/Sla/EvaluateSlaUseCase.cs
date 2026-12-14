using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.Ticketing.Application.Sla;

/// <summary>
/// Hợp đồng use case định kỳ quét và đánh giá vi phạm SLA cho các ticket đang hoạt động.
/// </summary>
public interface IEvaluateSla
{
    Task<SlaEvaluationResult> ExecuteAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Kết quả tổng hợp của một lần sweep đánh giá SLA.
/// </summary>
public sealed record SlaEvaluationResult(
    int ProcessedCount,
    int UpdatedCount,
    int ConflictCount,
    int FailedCount = 0)
{
    public string Outcome => FailedCount > 0
        ? FailedCount == ProcessedCount ? "Failure" : "PartialFailure"
        : ProcessedCount == 0 ? "NoWork" : "Success";
}

/// <summary>Lỗi ghi riêng một phiếu; adapter đã bỏ entity lỗi để batch tiếp tục an toàn.</summary>
internal sealed class SlaTicketWriteException(Exception inner) : Exception("Không thể ghi marker SLA của phiếu.", inner);

/// <summary>
/// Xử lý đánh giá vi phạm cam kết SLA cho các ticket:
/// - Quét qua các batch bằng Keyset pagination ổn định.
/// - Đánh giá từng đồng hồ tại thời điểm IClock.UtcNow hiện tại.
/// - Chỉ cập nhật khi trạng thái vi phạm thay đổi từ false sang true.
/// - Không để entity conflict làm hỏng quá trình xử lý các ticket tiếp theo.
/// </summary>
internal sealed class EvaluateSlaUseCase(
    ISlaEvaluationGateway gateway,
    IClock clock,
    int batchSize = EvaluateSlaUseCase.DefaultBatchSize) : IEvaluateSla
{
    public const int DefaultBatchSize = 100;

    public async Task<SlaEvaluationResult> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (batchSize is <= 0 or > 1000) throw new ArgumentOutOfRangeException(nameof(batchSize));
        var now = clock.UtcNow.UtcDateTime;
        Guid? cursor = null;
        int processed = 0;
        int updated = 0;
        int conflicts = 0;
        int failed = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = await gateway.GetActiveSlaTicketsBatchAsync(cursor, batchSize, cancellationToken);
            if (batch.Count == 0) break;

            foreach (var ticket in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                cursor = ticket.Id;
                processed++;

                var changed = ticket.EvaluateSlaBreach(now);
                if (changed)
                {
                    try
                    {
                        if (await gateway.UpdateBreachedMarkersAsync(ticket, cancellationToken)) updated++;
                        else conflicts++;
                    }
                    catch (SlaTicketWriteException)
                    {
                        failed++;
                    }
                }
            }

            if (batch.Count < batchSize) break;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new SlaEvaluationResult(processed, updated, conflicts, failed);
    }
}
