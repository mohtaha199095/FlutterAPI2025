using Microsoft.AspNetCore.SignalR;
using System.Threading.Tasks;

namespace WebApplication2.cls
{
    /// <summary>
    /// /hubs/payments — cashier clients join their drawer group to receive
    /// PaymentStatusChanged, TerminalMessage and OrphanPaymentFlagged events.
    /// </summary>
    public class PaymentsHub : Hub
    {
        public static string DrawerGroup(int companyId, int cashDrawerId) => "c" + companyId + "-drawer-" + cashDrawerId;

        public Task JoinDrawer(int companyId, int cashDrawerId) =>
            Groups.AddToGroupAsync(Context.ConnectionId, DrawerGroup(companyId, cashDrawerId));

        public Task LeaveDrawer(int companyId, int cashDrawerId) =>
            Groups.RemoveFromGroupAsync(Context.ConnectionId, DrawerGroup(companyId, cashDrawerId));
    }
}
