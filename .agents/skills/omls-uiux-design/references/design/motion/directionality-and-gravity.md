---
title: Directionality and gravity - animation in Windows apps
description: Learn about using direction of movement, direction of navigation, and gravity in animated scenes.
label: Directionality and gravity
template: detail.hbs
ms.date: 09/18/2024
ms.topic: article
doc-status: Published
ms.localizationpriority: medium
ms.custom: RS5
---
# Directionality and gravity

Directional signals help to solidify the mental model of the journey a user takes across experiences. It is important that the direction of any motion support both the continuity of the space as well as the integrity of the objects in the space.

​Directional movement is subject to forces like gravity. Applying forces to movement reinforces the natural feel of the motion.​

## Direction of movement​

Direction of movement corresponds to physical motion. Just like in nature, objects can move in any world axis - X,Y,Z. This is how we think of the movement of objects on the screen.
When you move objects, avoid unnatural collisions. ​Keep in mind where objects come from and go to, and always support higher level constructs that may be used in the scene, such as scroll direction or layout hierarchy.​

## Direction of navigation​

The direction of navigation between scenes in your app is conceptual. Users navigate forward and back. Scenes move in and out of view. These concepts combine with physical movement to guide the user.

When navigation causes an object to travel from the previous scene to the new scene, the object makes a simple A-to-B move on the screen. To ensure that the movement feels more physical, the standard easing is added, as well as the feeling of gravity.

For back navigation, the move is reversed (B-to-A). When the user navigates back, they have an expectation to be returned to the previous state as soon as possible. The timing is quicker, more direct, and uses the decelerate easing.

For example, a selected item can remain visible during forward and back navigation.

When navigation causes items on the screen to be replaced, its important to show where the exiting scene went to, and where the new scene is coming from.

This has several benefits:
​
- It solidifies the user's mental model of the space.
- The duration of the exiting scene provides more time to prepare content to be animated in for the incoming scene.​
- It improves the perceived performance of the app.​

There are 4 discreet directions of navigation to consider​.

**Forward-In**
Celebrate content entering the scene in a manner that does not collide with outgoing content. Content decelerates into the scene.

**Forward-Out**
Content exits quickly. Objects accelerate off screen.

**Backward-In**
Same as Forward-In, but reversed.

**Backward-Out**
Same as Forward-Out, but reversed.

## Gravity

Gravity makes your experiences feel more natural. Objects that move on the Z-axis and are not anchored to the scene by an onscreen affordance have the potential to be affected by gravity.​ As an object breaks free of the scene and before it reaches escape velocity, gravity pulls down on the object, creating a more natural curve of the object trajectory as it moves.

Gravity typically manifests when an object must jump from one scene to another.​ Because of this, connected animation uses the concept of gravity.

For example, a grid item can drop slightly as it leaves the top row and moves to the front.

## Related articles

- [Motion overview](../signature-experiences/motion.md)
- [Timing and easing](https://learn.microsoft.com/en-us/windows/apps/design/motion/timing-and-easing)
