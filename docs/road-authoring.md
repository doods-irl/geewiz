# Building roads in GeeWiz

Open **Road Transitions** in SampleProject to inspect a T-junction and a crossroads, a dirt track, a cobbled lane and two direct surface changes. The sample uses a flat ground mesh and a fixed camera.

## Draw or route

1. In **Terrain → Roads**, choose **Draw road** or **Find route**. Select a preset, then adjust the width and surface fade. The choices include two-lane asphalt, a four-lane arterial, a dirt track, a cobbled lane and a concrete road.
2. With **Join to roads it meets** on, finish a path at or across an existing road to form an intersection. Existing roads can use **Connect to Other Roads** on one component or **Connect All Roads** in the Terrain road selection tool. These commands can split roads, adjust approaches and grade terrain. Undo restores the group.
3. To restyle an existing road, use **Quick setup** on its Road component. This changes the cross-section and finish. The path, terrain, bridge settings and tint are preserved. After a big width change, inspect the shoulders and grade the ground again if needed.

## Start with one road

Under **Road → Split**, set **Cut at (m)** from the start of the spline.

- To change material, choose **After split** and click **Split Road**. The second section keeps the original width. Edit its surface in the inspector.
- To create a T, pick **Side road** and click **Branch left** or **Branch right**. Left and right follow the direction of the spline. A single undo restores the original road. The branch is a starter spline. Adjust its path and grade the terrain as needed. Branch buttons are hidden on bridge spans and near the ends. The branch tool does not automatically connect its far end.

## Control a junction

The main road supplies the surface and tint. **Junction Priority** in the road’s Surface section wins first, followed by width and then straightness. The junction inspector identifies the winner. **Through Traffic** leaves the main approach and its opposite free of stop bars if they are within 30 degrees of straight. This changes paint only. The option starts enabled for the T branch tool and disabled for existing intersections.

Set **Surface Fade** in metres on each approach. The default is seven metres, capped at half the visible section so opposite fades cannot overlap. Zero keeps a hard seam. Direct pairs need matching endpoints in three dimensions and both fades enabled. At a junction the fade starts at the visible mouth. It blends colour, wear, surface pattern, shoulder material and smoothness. A fade does not change lane count or taper the width between two roads.

For stacked crossings, the planner and graph treat endpoints separated vertically by eight metres or more as separate levels. A junction uses the group nearest its own elevation. Check closer overpasses manually. Keep the approaches reasonably straight near the centre and leave room for the corner radius. The visible approach and terrain grading ease into the junction while the authored spline remains editable.
