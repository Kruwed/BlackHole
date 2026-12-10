using System.Collections.Generic;
using System.Reactive.Linq;

namespace BlackHole.Fluent.Extensions;

public static class DynamicDataExtensions
{
	public static IObservable<bool> Empty<TObject, TKey>(this IObservableCache<TObject, TKey> changeSet) where TKey : notnull where TObject : notnull
	{
		return changeSet.CountChanged.Select(n => n == 0);
	}
}
