using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>Health bar. Polls the local player, which is replaced on rejoin and migration.</summary>
public class HudView : UIScreen
{
    private const float LowHealth = 0.3f;

    private readonly Label caption;
    private readonly Label value;
    private readonly VisualElement fill;
    private readonly List<PlayerRow> players = new List<PlayerRow>();

    private PlayerHealth health;
    private int lastHealth;

    public HudView(UIRoot ui, VisualElement root) : base(ui, root)
    {
        caption = Q<Label>("health-caption");
        value = Q<Label>("health-value");
        fill = Q<VisualElement>("health-fill");
        Root.Query().ForEach(element => element.pickingMode = PickingMode.Ignore);
    }

    public override void Tick()
    {
        if (health == null)
        {
            health = FindLocalPlayer();
            if (health == null)
                return;
            lastHealth = health.currentHealth;
        }

        int current = Mathf.Max(health.currentHealth, 0);
        float fraction = health.maxHealth > 0 ? Mathf.Clamp01((float)current / health.maxHealth) : 0f;
        bool dead = health.IsDead;

        caption.text = dead ? "RESPAWNING" : "HEALTH";
        value.text = dead ? "DEAD" : $"{current}/{health.maxHealth}";
        fill.style.width = Length.Percent(fraction * 100f);
        Root.EnableInClassList("hud--dead", dead);
        Root.EnableInClassList("hud--low", !dead && fraction <= LowHealth);

        if (current < lastHealth)
        {
            Root.AddToClassList("hud--hit");
            Root.schedule.Execute(() => Root.RemoveFromClassList("hud--hit")).ExecuteLater(160);
        }
        lastHealth = current;
    }

    private PlayerHealth FindLocalPlayer()
    {
        if (PlayerSpawner.Instance == null)
            return null;

        GameSession.GetPlayers(players);
        foreach (PlayerRow row in players)
        {
            if (!row.isLocal)
                continue;
            NetworkedPlayer player = PlayerSpawner.Instance.GetPlayer(row.playerId);
            return player != null ? player.GetComponent<PlayerHealth>() : null;
        }
        return null;
    }
}
