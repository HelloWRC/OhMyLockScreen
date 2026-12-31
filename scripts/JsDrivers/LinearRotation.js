const degreesPerSecond = 90;
const baseAngle = useValue();
const rotation = useLinear(degreesPerSecond);

return () => baseAngle() + rotation();
