#nullable enable
using System;
using System.Collections.Generic;

namespace Alive.Core
{
    /// <summary>
    /// Context passed exclusively during Bind Phase to resolve Capabilities,
    /// typed Knowledge handles, Signal subscriptions, and child subtrees.
    /// </summary>
    public interface IBindContext
    {
        AgentId AgentId { get; }
        NodePath CurrentPath { get; }
        ICapabilityResolver Capabilities { get; }
        IKnowledgeScope Knowledge { get; }
        ISignalBus Signals { get; }
        IAsyncInbox AsyncInbox { get; }
        IDynamicActivityHost DynamicHost { get; }
        ITypeCatalog Catalog { get; }

        /// <summary>
        /// Creates a child bind context with an extended NodePath and an optional local Knowledge Scope.
        /// </summary>
        IBindContext ForChild(NodeId childId, IKnowledgeScope? localScope = null);

        /// <summary>
        /// Binds a child Activity Definition using a derived child NodePath.
        /// </summary>
        IActivityInstance BindChild(IActivityDefinition definition, IKnowledgeScope? localScope = null);

        /// <summary>
        /// Reports a bind-time diagnostic (info, warning, or error).
        /// </summary>
        void ReportDiagnostic(BindDiagnostic diagnostic);
    }

    internal sealed class BindContext : IBindContext
    {
        private readonly ICapabilityResolver _rawCapabilities;
        private readonly List<BindDiagnostic> _diagnostics;

        public AgentId AgentId { get; }
        public NodePath CurrentPath { get; }
        public ICapabilityResolver Capabilities { get; }
        public IKnowledgeScope Knowledge { get; }
        public ISignalBus Signals { get; }
        public IAsyncInbox AsyncInbox { get; }
        public IDynamicActivityHost DynamicHost { get; }
        public ITypeCatalog Catalog { get; }

        public BindContext(
            AgentId agentId,
            NodePath currentPath,
            ICapabilityResolver rawCapabilities,
            IKnowledgeScope knowledge,
            ISignalBus signals,
            IAsyncInbox asyncInbox,
            IDynamicActivityHost dynamicHost,
            ITypeCatalog catalog,
            List<BindDiagnostic> diagnostics)
        {
            AgentId = agentId;
            CurrentPath = currentPath;
            _rawCapabilities = rawCapabilities;
            _diagnostics = diagnostics;
            Capabilities = new DiagnosticCapabilityResolver(rawCapabilities, currentPath, ReportDiagnostic);
            Knowledge = knowledge;
            Signals = signals;
            AsyncInbox = asyncInbox;
            DynamicHost = dynamicHost;
            Catalog = catalog;
        }

        public IBindContext ForChild(NodeId childId, IKnowledgeScope? localScope = null)
        {
            var nextPath = CurrentPath.Append(childId);
            return new BindContext(
                AgentId,
                nextPath,
                _rawCapabilities,
                localScope ?? Knowledge,
                Signals,
                AsyncInbox,
                DynamicHost,
                Catalog,
                _diagnostics);
        }

        public IActivityInstance BindChild(IActivityDefinition definition, IKnowledgeScope? localScope = null)
        {
            if (definition == null)
            {
                throw new ArgumentNullException(nameof(definition));
            }

            var childId = definition.Id.IsValid ? definition.Id : new NodeId(definition.GetType().Name);
            return definition.Bind(ForChild(childId, localScope));
        }

        public void ReportDiagnostic(BindDiagnostic diagnostic)
        {
            _diagnostics.Add(diagnostic);
        }
    }
}
