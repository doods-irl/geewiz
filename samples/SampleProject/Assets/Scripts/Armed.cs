// Armed: turns its object at the speed its Weapon says. Pick a Weapon asset for the field in the Inspector,
// then change the .asset file (here or in the Project panel) and watch it change while playing.

Weapon weapon;

void Update()
{
    if (weapon != null) Turn(0, weapon.damage * Time.Delta, 0);
}
