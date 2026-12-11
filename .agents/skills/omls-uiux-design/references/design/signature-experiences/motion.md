---
description: An overview of where and how motion is used in Windows
title: Motion in Windows
ms.date: 07/24/2024
ms.topic: article
keywords: windows 11, design, ui, uiux, motion
ms.localizationpriority: medium
---

# Motion in Windows

Motion describes the way the interface animates and responds to user interaction. Motion in Windows is reactive, direct, and context appropriate. It provides feedback to user input and reinforces spatial paradigms that support way-finding.

> [!TIP]
> This article describes how the [Fluent Design language](https://fluent2.microsoft.design/) is applied to Windows apps. For more information, see [**Fluent Design - Motion**](https://fluent2.microsoft.design/motion).

## Motion principles

These principles guide the use of motion in Windows.

### Connected: Elements of actions connect seamlessly

Elements that change position and size should visually connect from one state to another, even if they aren't connected under the hood. Users are guided to follow elements going from point to point, lowering the cognitive load of static state changes.

_Example:_ When a window transitions between floating, snapped, and maximized, it always feels like the same window.

![Window snapping in Microsoft Edge](images/motion-light-effortless.webp)

### Consistent: Elements should behave in similar ways when sharing entry points

Surfaces that share the same UI entry point should invoke and dismiss the same way to bring consistency to interactions. Each transition should respect the timing, easing, and direction of other elements so a surface feels cohesive.

_Example:_ All taskbar flyouts slide up when invoked, and slide down when dismissed.

![Windows taskbar flyouts](images/motion-consistent.webp)

### Responsive: The system responds and adapts to user input and choices

Clear indicators show the system recognizes and adapts gracefully to different input, postures, and orientations. Apps should build on OS behaviors to feel responsive, alive, and aid usage depending on input methods.

_Example:_ Taskbar icons spread out when keyboards are detached. Window edges invoke a different visual depending on cursor or touch input.

![Taskbar and window layouts for touch and pointer input](images/motion-adaptive.webp)

### Delightful: Unexpected moments of joy with purpose

Motion adds personality and energy to the experience in order to transform simple actions into moments of delight. These moments are always brief and fleeting, and help reinforce user actions.

_Example:_ Minimizing a window causes an app icon to bounce down, while restoring bounces an app icon up.

![Window and taskbar icon during minimize and restore](images/motion-minimize-restore.webp)

### Resourceful: Utilizes existing controls to bring consistency where possible

Avoid custom animations where possible. Use animation resources like [WinUI 3](https://learn.microsoft.com/en-us/windows/apps/winui/winui3/) controls for page transitions, in-page focus, and micro interactions. If you can't use WinUI controls, mimic existing OS behaviors based on where the app entry point lives.

_Example:_ [Page transitions](https://learn.microsoft.com/en-us/windows/apps/develop/motion/page-transitions), [connected animations](https://learn.microsoft.com/en-us/windows/apps/develop/motion/connected-animation), and [animated icons](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/animated-icon) are the recommended WinUI controls that add delightful and necessary motion to apps.

![Examples of Windows UI motion](images/motion-resourceful.webp)

## Examples

> [!div class="nextstepaction"]
> [Open the WinUI 3 Gallery app and see Motion examples in action](winui3gallery://category/Motion)

Explore the examples in the [WinUI Gallery source](https://github.com/microsoft/WinUI-Gallery).

## Usage

### Animation properties

Windows motion is fast, direct, and context-appropriate. Timing and easing curves are adjusted based on the purpose of the animation to create a coherent experience.

| Purpose | Definition | Ease | Timing | Used For |
|--|--|--|--|--|
| Direct Entrance | Fast – In| Cubic-bezier(0,0,0,1) | 167, 250, 333 | Position, Scale, Rotation|
| Existing Elements | Point to Point | Cubic-bezier(0.55,0.55,0,1) | 167, 250, 333ms | Position, Scale, Rotation|
| Direct Exit | Fast – Out | Cubic-bezier(0,0,0,1) |167ms| Position, Scale, Rotation (ALWAYS combine with fade out) |
| Gentle Exit | Soft – Out | Cubic-bezier(1,0,1,1) | 167ms | Position, Scale |
| Bare Minimum | Fade – In + Out | Linear | 83ms | Opacity |
| Strong Entrance  | Elastic In (3 Keyframes) |  (3 values below) | (3 values below)  | Position, Scale |
|                 | Keyframe 1 | Cubic-Bezier(0.85, 0, 0, 1) | 167ms | |
|                 | Keyframe 2 | Cubic-Bezier(0.85, 0, 0.75, 1) | 167ms | |
|                 | Keyframe 3 | Cubic-Bezier(0.85, 0, 0, 1) | 333ms | |

### Controls

This release of Windows introduces purposeful micro-interactions in [WinUI](https://learn.microsoft.com/en-us/windows/apps/winui/winui3/) controls. Add these controls to your app to help better organize information, and help your app's users transition from page to page, layer to layer, and state to state of an interaction.

#### Page Transition: Page-to-page transitions within the same surface

Use [page transitions](https://learn.microsoft.com/en-us/windows/apps/develop/motion/page-transitions) to transition smoothly from page to page, and configure animation directions to respect the flow of an app.

Page transitions guide your user's eyes to incoming and outgoing content, lowering cognitive load.

![Page navigation in Windows Settings](images/motion-page-transitions.webp)

#### Connected Animation: Layer-to-layer transitions within the same page

Use [connected animations](https://learn.microsoft.com/en-us/windows/apps/develop/motion/connected-animation) to highlight specific pieces of information within a page or surface, while retaining context.

Connected animations give focus to selected elements, and seamlessly transition between the focused and non-focused states.

![Connected navigation in Microsoft Store](images/motion-connected-animations.webp)

#### Animated Icon: Adds delight and reveals information through micro interactions

Use [animated icons](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/animated-icon) to implement lightweight, vector-based icons and illustrations with motion using [Lottie](https://learn.microsoft.com/en-us/windows/communitytoolkit/animations/lottie) animations.

Animated icons draw attention to specific entry points, provide feedback from state to state, and add delight to an interaction.

![Examples of Windows icon controls](images/motion-animated-icons.webp)
