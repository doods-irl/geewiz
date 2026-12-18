// NetBell: a bell any player can ring (E, from NetPlayer). Clients ask the server with a [ServerRpc]; the server counts
// the rings in a [Synced] field (so every machine shows the same number) and tells everyone who rang with a [ClientRpc].

[Synced(nameof(Show))] int rings;
Entity status;   // a UI Text for the count

void Start() => Show();

public void Ring() => CallServer(nameof(RingOnServer));

[ServerRpc(RequireOwner = false)]
void RingOnServer()
{
    rings++;
    Show();
    CallClients(nameof(Rang), Network.Sender ?? 0);
}

[ClientRpc]
void Rang(int who) => Log($"Player {who} rang the bell.");

void Show()
{
    if (status?.Get<UIText>() is { } text)
        text.Text = $"<b>{(Network.IsActive ? Network.Role.ToString() : "Not networked")}</b>   Bell rung <color=#ffd166>{rings}</color> times   (move: WASD, ring: E)";
}
