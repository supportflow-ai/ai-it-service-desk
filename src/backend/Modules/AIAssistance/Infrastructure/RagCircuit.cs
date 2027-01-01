using ServiceDesk.SharedKernel.Application.Abstractions;

namespace ServiceDesk.Modules.AIAssistance.Infrastructure;

/// <summary>Ngắt mạch riêng cho truy vấn Embedding/RAG, kế thừa cùng ngưỡng với <see cref="ClassificationCircuit"/>.</summary>
internal sealed class RagCircuit(IClock clock) : ClassificationCircuit(clock);
