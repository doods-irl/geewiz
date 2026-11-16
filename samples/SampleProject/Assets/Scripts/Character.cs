// Character: shows how a layout block designs the Inspector.

string title = "Wanderer";
int strength = 10, dexterity = 12, constitution = 14, wisdom = 8, intellect = 13, charisma = 11;
float health = 80;
float maxHealth = 100;
Color tint = Color.Hex("#e8a33d");

layout {
    hide unlisted
    "Title" title

    group "Abilities" {
        table2x3("STR" strength, "DEX" dexterity,
                 "CON" constitution, "WIS" wisdom,
                 "INT" intellect, "CHA" charisma)
    }

    vitals(health, maxHealth)       // a template from Assets/Layouts/Common.layout

    tabs {
        tab "Look" { tint  MeshRenderer.shape }
        tab "Where" { Transform.position }
    }
    button "Full heal" -> Heal()
}

void Heal() => health = maxHealth;

void Start() => Log($"{title}: {health}/{maxHealth} HP");
