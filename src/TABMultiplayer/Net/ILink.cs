namespace TABMultiplayer.Net
{
    /// <summary>A reliable, ordered connection to the other player that carries one text message at a time.</summary>
    internal interface ILink
    {
        void Send(string message);

        void Close();
    }
}
