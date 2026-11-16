// Tentacle: drives the Animator beside it. Hold Space to excite it (it waves), press C to make it curl.
// Animation events from the controller arrive as OnAnimationEvent(name).

void Update()
{
    var animator = Get<Animator>()!;
    animator.SetBool("excited", Input.Down(Key.Space));
    if (Input.Pressed(Key.C)) animator.SetTrigger("curl");
}

void OnAnimationEvent(string name) => Log($"{Name}: {name}");
