namespace T6.Game;

// The actor survives an in-place map restart; the game replaces its bank.
// Resolve only through the explicitly bound game owner at each use.
internal sealed class T6MantleAnimationBinding
{
    Func<IT6MantleAnims>? source;
    public void Bind(Func<IT6MantleAnims> source) => this.source = source ?? throw new ArgumentNullException(nameof(source));
    public IT6MantleAnims? Current => source?.Invoke();
}

