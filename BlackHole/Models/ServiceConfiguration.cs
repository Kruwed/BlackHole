using BlackHole.Helpers;

namespace BlackHole.Models;

public class ServiceConfiguration
{
	public ServiceConfiguration(int dropUnconfirmedTransactionsAfterDays = Constants.DefaultMaxDaysInMempool)
	{
		DropUnconfirmedTransactionsAfterDays = dropUnconfirmedTransactionsAfterDays;
	}

	public int DropUnconfirmedTransactionsAfterDays { get; }
}
