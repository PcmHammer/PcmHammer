// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PcmHacking
{
    public partial class Vehicle
    {
        /// <summary>
        /// Read the stored, pending and permanent codes from the selected module.
        /// </summary>
        /// <remarks>
        /// All three lists, because which one a code is in is most of what it tells you: a pending
        /// code is a hint, a stored one has lit the lamp, and a permanent one will not clear until
        /// the module is satisfied the fault is gone.
        ///
        /// A list that returns nothing is not an error. Modules routinely answer one service and
        /// refuse another, and "no pending codes" and "pending codes not supported" look the same
        /// from here - neither is worth stopping for.
        /// </remarks>
        public async Task<IReadOnlyList<DiagnosticCode>> ReadTroubleCodes(
            DiagnosticCodeDefinitions definitions, CancellationToken cancellationToken)
        {
            List<DiagnosticCode> found = new List<DiagnosticCode>();

            await this.SetDeviceTimeout(TimeoutScenario.ReadProperty);

            // Anything left from whatever was using the bus before this.
            this.ClearDeviceMessageQueue();

            bool onVPW = this.LastDetectedBus != BusProtocol.Can500k;

            if (onVPW)
            {
                // The manufacturer's own service first: it reports everything the module holds,
                // where the generic services only admit to emissions codes that have matured. Its
                // replies come back to the tool, so the usual filters already carry them.
                IReadOnlyList<DiagnosticCode>? reported = await this.ReadTroubleCodesByStatus(definitions, cancellationToken);
                if (reported != null)
                {
                    return reported;
                }

                // Widened for this operation only, then put back: the answers to these questions
                // are not addressed to the tool, so the filters the rest of the app runs with
                // exclude them. CAN carries no header to filter on, so this is VPW's problem only.
                if (!await this.protocol.SetBusFilters(BusFilters.VPWDiagnostics))
                {
                    // Said out loud, because an interface that could not widen will report no codes
                    // whether or not there are any, and that is worth distrusting.
                    this.logger.AddUserMessage(
                        "This interface could not listen for the replies to these questions, " +
                        "so codes may be missed.");
                }
            }

            try
            {
                foreach (DiagnosticCodeKind kind in
                    new[] { DiagnosticCodeKind.Stored, DiagnosticCodeKind.Pending, DiagnosticCodeKind.Permanent })
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }

                    IReadOnlyList<ushort> raw = this.LastDetectedBus == BusProtocol.Can500k
                        ? await this.ReadTroubleCodesOverCan(kind, cancellationToken)
                        : await this.ReadTroubleCodesOverVPW(kind, cancellationToken);

                    foreach (ushort code in raw)
                    {
                        // The same code can be both stored and permanent, and both are worth
                        // showing; the same code twice in one list is padding, and is not.
                        if (!found.Any(x => x.Raw == code && x.Kind == kind))
                        {
                            found.Add(definitions.Describe(code, kind));
                        }
                    }
                }
            }
            finally
            {
                if (onVPW)
                {
                    await this.protocol.RestoreBusFilters();
                }
            }

            return found;
        }

        /// <summary>
        /// Read the codes through the manufacturer's status-mask service, or null if the module
        /// does not offer it - in which case the caller falls back to the generic services.
        /// </summary>
        /// <remarks>
        /// One request. The module sends a message per code and ends with a terminator, so an empty
        /// list is a single reply - there is nothing to gain by asking for a count first. The replies
        /// are collected until the terminator, a refusal, or a quiet bus.
        /// </remarks>
        private async Task<IReadOnlyList<DiagnosticCode>?> ReadTroubleCodesByStatus(
            DiagnosticCodeDefinitions definitions, CancellationToken cancellationToken)
        {
            // A code and its status; code 0 is the terminator.
            Response<(ushort code, byte status)> Decode(Message message)
            {
                if (this.vpw.IsTroubleCodeStatusRefusal(message))
                {
                    return Response.Create(ResponseStatus.Refused, ((ushort)0, (byte)0));
                }

                if (!this.vpw.IsTroubleCodeStatusReply(message))
                {
                    return Response.Create(ResponseStatus.UnexpectedResponse, ((ushort)0, (byte)0));
                }

                // A status reply that does not parse is the terminator, so the module has nothing
                // further to send.
                return this.vpw.TryParseTroubleCodeByStatus(message, out ushort code, out byte status)
                    ? Response.Create(ResponseStatus.Success, (code, status))
                    : Response.Create(ResponseStatus.Success, ((ushort)0, (byte)0));
            }

            bool IsLast(Response<(ushort code, byte status)> reply) =>
                reply.Status != ResponseStatus.Success || reply.Value.code == 0;

            // Bounded only against a module that never terminates; a quiet bus ends it first.
            Response<IReadOnlyList<Response<(ushort code, byte status)>>> replies = await this.protocol.RequestAll(
                this.vpw.CreateTroubleCodeListRequest(),
                Decode,
                cancellationToken,
                isLast: IsLast,
                clearInterface: false);

            if (replies.Status == ResponseStatus.Error)
            {
                return null;
            }

            if (replies.Value.Any(reply => reply.Status != ResponseStatus.Success))
            {
                this.logger.AddDebugMessage("This PCM does not support reading codes by status.");
                return null;
            }

            List<DiagnosticCode> found = new List<DiagnosticCode>();
            bool complete = false;
            foreach (Response<(ushort code, byte status)> reply in replies.Value)
            {
                if (reply.Value.code == 0)
                {
                    complete = true;
                    break;
                }

                if (!found.Any(x => x.Raw == reply.Value.code))
                {
                    found.Add(new DiagnosticCode(
                        reply.Value.code,
                        DiagnosticCodeKind.Reported,
                        definitions.DescriptionFor(DiagnosticCode.Decode(reply.Value.code)),
                        reply.Value.status));
                }
            }

            if (replies.Status == ResponseStatus.Cancelled)
            {
                return found;
            }

            if (!complete)
            {
                // Whatever is still coming would otherwise be read as an answer to the next thing
                // asked, which is how a list of codes turns into a mystery.
                this.logger.AddDebugMessage("The code list did not finish; discarding what follows.");
                this.ClearDeviceMessageQueue();
                return found.Count > 0 ? found : null;
            }

            return found;
        }

        /// <summary>
        /// The most messages read for one generic trouble code service, dropped ones included.
        /// </summary>
        private const int MaxTroubleCodeReads = 10;

        private async Task<IReadOnlyList<ushort>> ReadTroubleCodesOverVPW(
            DiagnosticCodeKind kind, CancellationToken cancellationToken)
        {
            // A module's codes, possibly none, or its refusal; the module is named in the log.
            Response<(byte source, List<ushort> codes)> Decode(Message message)
            {
                TroubleCodeReply reply = this.vpw.ParseTroubleCodes(
                    message, kind, out byte source, out List<ushort> batch);
                switch (reply)
                {
                    case TroubleCodeReply.Codes:
                        return Response.Create(ResponseStatus.Success, (source, batch));

                    case TroubleCodeReply.Refused:
                        // Said once rather than per service: three refusals in a row is one fact.
                        this.logger.AddDebugMessage(
                            $"Module {source:X2} does not support service {VPW.TroubleCodeMode(kind):X2}.");
                        return Response.Create(ResponseStatus.Refused, (source, batch));

                    default:
                        return Response.Create(ResponseStatus.UnexpectedResponse, (source, batch));
                }
            }

            // Several replies: the request is functional, so more than one module may answer, and a
            // module with more codes than fit in one message sends several. A refusal is definitive,
            // so there is nothing to wait for after one - and waiting costs a full receive timeout
            // per service.
            Response<IReadOnlyList<Response<(byte source, List<ushort> codes)>>> replies = await this.protocol.RequestAll(
                this.vpw.CreateTroubleCodeRequest(kind),
                Decode,
                cancellationToken,
                isLast: reply => reply.Status != ResponseStatus.Success,
                maxReads: MaxTroubleCodeReads,
                clearInterface: false);

            return replies.Value
                .Where(reply => reply.Status == ResponseStatus.Success)
                .SelectMany(reply => reply.Value.codes)
                .ToList();
        }

        private async Task<IReadOnlyList<ushort>> ReadTroubleCodesOverCan(
            DiagnosticCodeKind kind, CancellationToken cancellationToken)
        {
            // One reply. A refusal ends it: nothing more to wait for on this service.
            Response<List<ushort>> parsed = await this.protocol.Request(
                this.gmlan.CreateTroubleCodeRequest(kind),
                message => this.gmlan.ParseTroubleCodes(message, kind),
                cancellationToken,
                maxTimeouts: 1,
                sends: 1,
                clearInterface: false);

            if (parsed.Status == ResponseStatus.Success)
            {
                return parsed.Value;
            }

            return Array.Empty<ushort>();
        }

        /// <summary>
        /// Clear the stored codes. Permanent codes are not affected - only the module clears those.
        /// </summary>
        public async Task<bool> ClearTroubleCodes(CancellationToken cancellationToken)
        {
            await this.SetDeviceTimeout(TimeoutScenario.ReadProperty);

            Message request = this.LastDetectedBus == BusProtocol.Can500k
                ? this.gmlan.CreateClearDiagnosticsRequest()
                : this.vpw.CreateClearDiagnosticTroubleCodesRequest();

            return await this.protocol.SendMessage(request);
        }
    }
}
