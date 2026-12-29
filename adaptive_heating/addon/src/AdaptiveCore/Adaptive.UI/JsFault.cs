using Microsoft.JSInterop;

namespace Adaptive.UI;

/// <summary>A failed script call that a page outlives.</summary>
public static class JsFault
{
	public static bool IsSurvivable(Exception e) => e is JSDisconnectedException or JSException or OperationCanceledException;
}
