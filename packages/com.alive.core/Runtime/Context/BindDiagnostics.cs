#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

namespace Alive.Core
{
    public enum DiagnosticSeverity : byte
    {
        Info = 0,
        Warning = 1,
        Error = 2
    }

    public readonly struct BindDiagnostic
    {
        public NodePath Path { get; }
        public DiagnosticSeverity Severity { get; }
        public string Code { get; }
        public string Message { get; }
        public Type? RelatedType { get; }

        public BindDiagnostic(
            NodePath path,
            DiagnosticSeverity severity,
            string code,
            string message,
            Type? relatedType = null)
        {
            Path = path;
            Severity = severity;
            Code = code ?? string.Empty;
            Message = message ?? string.Empty;
            RelatedType = relatedType;
        }

        public override string ToString() => $"[{Severity}] {Code} at '{Path}': {Message}";
    }

    public sealed class BindValidationReport
    {
        private readonly List<BindDiagnostic> _diagnostics;

        public IReadOnlyList<BindDiagnostic> Diagnostics => _diagnostics;
        public bool HasErrors { get; }
        public bool IsValid => !HasErrors;

        public BindValidationReport(List<BindDiagnostic> diagnostics)
        {
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            for (int i = 0; i < _diagnostics.Count; i++)
            {
                if (_diagnostics[i].Severity == DiagnosticSeverity.Error)
                {
                    HasErrors = true;
                    break;
                }
            }
        }

        public void ThrowIfInvalid(AgentId agentId)
        {
            if (HasErrors)
            {
                throw new AgentBindException(agentId, this);
            }
        }
    }

    public sealed class AgentBindException : InvalidOperationException
    {
        public AgentId AgentId { get; }
        public BindValidationReport Report { get; }

        public AgentBindException(AgentId agentId, BindValidationReport report)
            : base(FormatMessage(agentId, report))
        {
            AgentId = agentId;
            Report = report;
        }

        private static string FormatMessage(AgentId agentId, BindValidationReport report)
        {
            var sb = new StringBuilder();
            sb.Append("Failed to bind Agent '").Append(agentId).AppendLine("':");
            for (int i = 0; i < report.Diagnostics.Count; i++)
            {
                var d = report.Diagnostics[i];
                if (d.Severity == DiagnosticSeverity.Error)
                {
                    sb.Append("  - ").AppendLine(d.ToString());
                }
            }

            return sb.ToString();
        }
    }
}
