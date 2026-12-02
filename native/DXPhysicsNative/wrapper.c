// DXPhysicsNative.dll replacement for They Are Billions (TABMultiplayer project).
//
// A re-implementation, from a functional description, of the 44 functions the game's
// physics library exports. It is built on Chipmunk2D 7.0.0 (MIT, see ../chipmunk) with
// cpFloat = float and a few marked changes (see ../chipmunk/TABMP-CHANGES.md): the original's
// collision filter, an address-independent order of separate callbacks, and one fixed choice
// of cosf/sinf/powf (tabmp_math.c).
//
// Besides the 44 original exports there is one extra, TABMP_MathMode, so the mod can tell
// this DLL (and its math mode) from the original.
//
// Handles given to the game are raw Chipmunk pointers: a "body" is a cpBody*, a "shape"
// a cpShape*, a "space" a cpSpace*. Some functions keep odd behaviour of the original on
// purpose (marked "quirk"), because the game's results depend on it.
//
// Not reproduced: the original's anti-tamper check (it reads DXPhysicsNative.cfg, sums the
// bytes of the running exe, and on a mismatch slows or breaks Space_Step after some
// hundred steps). Here Space_Step is always a plain cpSpaceStep.

#include <stdio.h>
#include <stdlib.h>
#include <stdint.h>
#include <string.h>
#include <math.h>

#include "chipmunk/chipmunk_private.h"

#define EXPORT __declspec(dllexport)

// Callback types used by the game (cdecl = the normal x64 convention).
typedef cpBool (*CollisionCallback)(void *userDataA, void *userDataB);
typedef void (*SeparationCallback)(void *userDataA, void *userDataB);
typedef void (*EntityCallback)(void *userData);

// Global state. The callbacks are global (not per space), like in the original.
static cpSpace *g_space = NULL;               // last space made by Space_Create (used by Body_SetAngle)
static CollisionCallback g_onCollision = NULL;
static SeparationCallback g_onSeparation = NULL;

// collisionBias of a new space: powf(0.9f, 60.0f) as the original's C runtime computes it.
// Hard-coded so the result does not depend on the math library we link.
// TABMP: value read from a space made by the original DLL (cpSpace offset 0x1c).
#define TABMP_COLLISION_BIAS_BITS 0x3AEB8990u   // 0.0017970074f

static float FloatFromBits(uint32_t bits){ float f; memcpy(&f, &bits, sizeof f); return f; }

// OutputDebugStringA from kernel32 (declared here to avoid pulling in windows.h).
__declspec(dllimport) void __stdcall OutputDebugStringA(const char *text);

// ---------------------------------------------------------------------------------------
// Collision handler for (collision type 1, collision type 0): forwards to the game.
// The bodies are passed in the arbiter's own order (not swapped), like the original.

static cpBool WrapperBegin(cpArbiter *arb, cpSpace *space, cpDataPointer data)
{
	return g_onCollision(arb->body_a->userData, arb->body_b->userData);
}

static void WrapperSeparate(cpArbiter *arb, cpSpace *space, cpDataPointer data)
{
	g_onSeparation(arb->body_a->userData, arb->body_b->userData);
}

// ---------------------------------------------------------------------------------------
// Demo and sanity functions

// The "Hello Chipmunk" demo: a ball falls on a slanted line for 2 seconds and the
// positions are printed. It changes nothing else; the game calls it through Sumar.
EXPORT void Algo(void)
{
	cpSpace *space = cpSpaceNew();
	space->gravity = cpvzero;

	cpShape *ground = cpSegmentShapeNew(space->staticBody, cpv(-20, 5), cpv(20, -5), 0);
	cpShapeSetFriction(ground, 1);
	cpSpaceAddShape(space, ground);

	cpFloat radius = 5;
	cpFloat mass = 1;
	cpFloat moment = cpMomentForCircle(mass, 0, radius, cpvzero);
	cpBody *ball = cpSpaceAddBody(space, cpBodyNew(mass, moment));
	cpBodySetPosition(ball, cpv(0, 15));

	cpShape *ballShape = cpSpaceAddShape(space, cpCircleShapeNew(ball, radius, cpvzero));
	cpShapeSetFriction(ballShape, 0.7f);

	cpFloat timeStep = 1.0f/60.0f;
	for(cpFloat time = 0; time < 2; time += timeStep){
		cpVect pos = cpBodyGetPosition(ball);
		cpVect vel = cpBodyGetVelocity(ball);
		printf("Time is %5.2f. ballBody is at (%5.2f, %5.2f). It's velocity is (%5.2f, %5.2f)\n",
			time, pos.x, pos.y, vel.x, vel.y);
		cpSpaceStep(space, timeStep);
	}

	cpShapeFree(ballShape);
	cpShapeFree(ground);
	cpBodyFree(ball);
	cpSpaceFree(space);
}

// Runs the demo, writes a debug line and returns (a, b) as floats. The game calls
// Sumar(1, 1) to check that the library loads.
EXPORT cpVect Sumar(int a, int b)
{
	Algo();
	OutputDebugStringA("This is an output");
	return cpv((cpFloat)a, (cpFloat)b);
}

// ---------------------------------------------------------------------------------------
// Space

// 1.0 while the space is locked (inside a step or query), else 0.0.
EXPORT float Space_IsLocked(cpSpace *space)
{
	return space->locked > 0 ? 1.0f : 0.0f;
}

// Advances the simulation by dt seconds.
EXPORT void Space_Step(cpSpace *space, float dt)
{
	cpSpaceStep(space, dt);
}

// Makes a new space: gravity and iterations from the caller, low damping, no sleeping,
// and one collision handler (type 1 against type 0) that calls the game's callbacks.
EXPORT cpSpace *Space_Create(float gravityX, float gravityY, int iterations)
{
	cpSpace *space = (cpSpace *)cpcalloc(1, sizeof(cpSpace));
	cpSpaceInit(space);
	space->collisionBias = FloatFromBits(TABMP_COLLISION_BIAS_BITS);

	space->gravity = cpv(gravityX, gravityY);
	cpSpaceSetIterations(space, iterations);   // aborts the process if iterations <= 0

	cpCollisionHandler *handler = cpSpaceAddCollisionHandler(space, 1, 0);
	handler->beginFunc = WrapperBegin;
	handler->separateFunc = WrapperSeparate;

	space->damping = 0.001f;
	space->collisionSlop = 0.1f;

	g_space = space;
	return space;
}

// Sets the game's collision-begin callback (global; the space argument is ignored).
EXPORT void Space_SetCollisionCallback(cpSpace *space, CollisionCallback fn)
{
	g_onCollision = fn;
}

// Sets the game's separation callback (global; the space argument is ignored).
EXPORT void Space_SetSeparationCallback(cpSpace *space, SeparationCallback fn)
{
	g_onSeparation = fn;
}

// ---------------------------------------------------------------------------------------
// Queries. All use the filter {group 0, categories 0, mask}: with the changed filter a
// shape matches iff (shape.categories & mask) != 0. Unless noted, the space is NOT locked
// and the dynamic tree is visited before the static tree. A body with several matching
// shapes is reported once per shape.

// Common part of the box queries: filter and bounding-box test, then a per-query check.
typedef void (*ShapeVisit)(cpShape *shape, void *ctx);

struct BoxQuery {
	cpBB bb;
	cpShapeFilter filter;
	ShapeVisit visit;
	void *ctx;
};

static cpCollisionID BoxQueryFunc(struct BoxQuery *q, cpShape *shape, cpCollisionID id, void *unused)
{
	if(!cpShapeFilterReject(shape->filter, q->filter) && cpBBIntersects(q->bb, shape->bb)){
		q->visit(shape, q->ctx);
	}
	return id;
}

static void RunBoxQuery(cpSpace *space, cpBB bb, uint32_t mask, ShapeVisit visit, void *ctx)
{
	struct BoxQuery q = {bb, {0, 0, mask}, visit, ctx};
	cpSpatialIndexQuery(space->dynamicShapes, &q, bb, (cpSpatialIndexQueryFunc)BoxQueryFunc, NULL);
	cpSpatialIndexQuery(space->staticShapes, &q, bb, (cpSpatialIndexQueryFunc)BoxQueryFunc, NULL);
}

// Area query: reports the body userData of every shape whose box touches the rectangle.
static void AreaVisit(cpShape *shape, void *fn)
{
	((EntityCallback)fn)(shape->body->userData);
}

EXPORT void Space_GetBodiesInArea(cpSpace *space, float x1, float y1, float x2, float y2, uint32_t mask, EntityCallback func)
{
	RunBoxQuery(space, cpBBNew(x1, y1, x2, y2), mask, AreaVisit, (void *)func);
}

// Radius query: shapes in the square around (x, y) whose BODY centre is within r.
// A distance equal to r (or NaN) counts as inside.
struct RadiusCtx {
	float x, y, rr;
	EntityCallback func;
};

static void RadiusVisit(cpShape *shape, void *data)
{
	struct RadiusCtx *c = (struct RadiusCtx *)data;
	cpBody *body = shape->body;
	float dy = c->y - body->p.y;
	float dx = c->x - body->p.x;
	if(dy*dy + dx*dx > c->rr) return;
	c->func(body->userData);
}

EXPORT void Space_GetBodiesInRadius(cpSpace *space, float x, float y, float r, uint32_t mask, EntityCallback func)
{
	struct RadiusCtx c = {x, y, r*r, func};
	RunBoxQuery(space, cpBBNew(x - r, y - r, r + x, r + y), mask, RadiusVisit, &c);
}

// Same as the radius query, but writes up to maxElements body userData values into an
// array and returns how many were written.
struct RadiusFastCtx {
	float x, y, rr, maxElements;
	void **elements;
	int count;
};

static void RadiusFastVisit(cpShape *shape, void *data)
{
	struct RadiusFastCtx *c = (struct RadiusFastCtx *)data;
	if((float)c->count >= c->maxElements) return;
	cpBody *body = shape->body;
	float dy = c->y - body->p.y;
	float dx = c->x - body->p.x;
	if(dy*dy + dx*dx > c->rr) return;
	c->elements[c->count++] = body->userData;
}

EXPORT int Space_GetBodiesInRadiusFast(cpSpace *space, float x, float y, float r, uint32_t mask, int maxElements, void **elements)
{
	struct RadiusFastCtx c = {x, y, r*r, (float)maxElements, elements, 0};
	RunBoxQuery(space, cpBBNew(x - r, y - r, r + x, r + y), mask, RadiusFastVisit, &c);
	return c.count;
}

// Nearest query: the shape whose body centre is closest to (x, y). Returns the SHAPE's
// userData if that body is close enough, else NULL.
// Quirk: the search box reaches 2r to the right and top, but only r to the left and bottom.
struct NearestCtx {
	float best;
	cpShape *bestShape;
	float x, y;
};

static void NearestVisit(cpShape *shape, void *data)
{
	struct NearestCtx *c = (struct NearestCtx *)data;
	cpVect p = shape->body->p;
	float dy = p.y - c->y;
	float dx = p.x - c->x;
	float d2 = dy*dy + dx*dx;
	if(d2 < c->best){   // strict: the first one found wins a tie
		c->best = d2;
		c->bestShape = shape;
	}
}

EXPORT void *Space_GetNearestBody(cpSpace *space, float x, float y, float r, uint32_t mask)
{
	struct NearestCtx c = {9999999.0f, NULL, x, y};
	RunBoxQuery(space, cpBBNew(x - r, y - r, (x + r) + r, (y + r) + r), mask, NearestVisit, &c);

	cpShape *shape = c.bestShape;
	if(!shape) return NULL;

	cpVect p = shape->body->p;
	float dy = p.y - y;
	float dx = p.x - x;
	float d2 = dy*dy + dx*dx;
	if(shape->klass->type == CP_CIRCLE_SHAPE){
		float lim = r + ((cpCircleShape *)shape)->r;
		if(d2 < lim*lim) return shape->userData;
	} else {
		if(d2 < r*r) return shape->userData;
	}
	return NULL;
}

// Ray cast: the first non-sensor shape hit by the segment (static tree first, then the
// dynamic tree up to the best hit so far). Returns its body's userData, or NULL.
EXPORT void *Space_RayCast(cpSpace *space, float x1, float y1, float x2, float y2, float radius, uint32_t mask)
{
	cpShapeFilter filter = {0, 0, mask};
	cpSegmentQueryInfo info;
	cpShape *shape = cpSpaceSegmentQueryFirst(space, cpv(x1, y1), cpv(x2, y2), radius, filter, &info);
	return shape ? shape->body->userData : NULL;
}

// Free space along a segment: its length minus the box width of every shape it hits
// (sensors included). This query locks the space, like stock Chipmunk.
static void AccumulateWidth(cpShape *shape, cpVect point, cpVect normal, cpFloat alpha, void *data)
{
	float *acc = (float *)data;
	*acc = (shape->bb.r + *acc) - shape->bb.l;
}

EXPORT float Space_GetAvailableSpace(cpSpace *space, float x1, float y1, float x2, float y2, float radius, uint32_t mask)
{
	float acc = 0.0f;
	cpShapeFilter filter = {0, 0, mask};
	cpSpaceSegmentQuery(space, cpv(x1, y1), cpv(x2, y2), radius, filter, AccumulateWidth, &acc);
	float dy = y1 - y2;
	float dx = x1 - x2;
	return sqrtf(dy*dy + dx*dx) - acc;
}

// ---------------------------------------------------------------------------------------
// Body creation and removal

// Makes a dynamic body with the moment of a solid circle, adds it and places it.
static cpBody *NewBody(cpSpace *space, float mass, float moment, float x, float y)
{
	cpBody *body = (cpBody *)cpcalloc(1, sizeof(cpBody));
	cpBodyInit(body, mass, moment);
	cpSpaceAddBody(space, body);
	cpBodySetPosition(body, cpv(x, y));
	return body;
}

// Adds a wrapper-made shape: no friction, collision type 0.
static void AddMainShape(cpSpace *space, cpShape *shape)
{
	cpSpaceAddShape(space, shape);
	cpShapeSetFriction(shape, 0.0f);
	cpShapeSetCollisionType(shape, 0);
}

// A body without any shape (circle moment). Shape-based functions crash on it.
EXPORT cpBody *Body_Create(cpSpace *space, float mass, float x, float y, float radius)
{
	return NewBody(space, mass, cpMomentForCircle(mass, 0.0f, radius, cpvzero), x, y);
}

// A dynamic body with one circle shape of the given radius (the shape adds no mass).
EXPORT cpBody *Body_CreateCircle(cpSpace *space, float mass, float x, float y, float radius)
{
	cpBody *body = NewBody(space, mass, cpMomentForCircle(mass, 0.0f, radius, cpvzero), x, y);
	AddMainShape(space, cpCircleShapeNew(body, radius, cpvzero));
	return body;
}

// A dynamic body with one box shape (centred, rounding radius 0.05).
EXPORT cpBody *Body_CreateRectangle(cpSpace *space, float mass, float x, float y, float width, float height)
{
	cpBody *body = NewBody(space, mass, cpMomentForBox(mass, width, height), x, y);
	AddMainShape(space, cpBoxShapeNew(body, width, height, 0.05f));
	return body;
}

// Adds a sensor shape to a body: 1 = circle with radius = width (quirk: not width/2),
// 2 = box. Other values return NULL. The sensor becomes the body's "head" shape, which
// the other Body_* shape functions act on.
EXPORT cpShape *Body_AddSensor(cpBody *body, int shapeKind, float width, float height, uint32_t categoryMask, uint32_t collisionMask)
{
	cpShape *shape;
	if(shapeKind == 1){
		shape = cpCircleShapeNew(body, width, cpvzero);
	} else if(shapeKind == 2){
		shape = cpBoxShapeNew(body, width, height, 0.05f);
	} else {
		return NULL;
	}
	cpSpaceAddShape(body->space, shape);
	cpShapeSetFriction(shape, 0.0f);
	cpBodyActivate(shape->body);
	shape->filter.categories = categoryMask;
	shape->filter.mask = collisionMask;
	shape->sensor = cpTrue;
	return shape;
}

// Removes the body and all its shapes from its space and frees them. Removing a shape
// that still touches another reports a separation. Aborts if the space is locked.
EXPORT void Body_Dispose(cpBody *body)
{
	cpShape *shape;
	while((shape = body->shapeList) != NULL){
		cpSpaceRemoveShape(body->space, shape);
		cpShapeFree(shape);
	}
	cpSpaceRemoveBody(body->space, body);
	cpBodyFree(body);
}

// ---------------------------------------------------------------------------------------
// Shape access (all act on body->shapeList, the most recently added shape)

// The body's head shape.
EXPORT cpShape *Body_GetShape(cpBody *body)
{
	return body->shapeList;
}

// The shape's userData.
EXPORT void *Shape_GetUserData(cpShape *shape)
{
	return shape->userData;
}

// Quirk: sets a circle's radius to w/2, or writes four body-local corners into a box's
// world vertex cache (no mass, bounding box or index update; the next shape update
// overwrites the box corners again).
EXPORT void Body_SetSize(cpBody *body, float w, float h)
{
	cpShape *shape = body->shapeList;
	if(!shape) return;
	if(shape->klass->type == CP_CIRCLE_SHAPE){
		((cpCircleShape *)shape)->r = w*0.5f;
		return;
	}
	struct cpSplittingPlane *planes = ((cpPolyShape *)shape)->planes;
	planes[0].v0 = cpv(w*0.5f, h*0.5f);
	planes[1].v0 = cpv(w*0.5f, h*-0.5f);
	planes[2].v0 = cpv(w*-0.5f, h*-0.5f);
	planes[3].v0 = cpv(w*-0.5f, h*0.5f);
}

// Circle: (2r, 2r). Box: differences of the world vertices, which gives (w, -h) for an
// unrotated box (quirk; the game takes the absolute value). No shape: (0, 0).
EXPORT cpVect Body_GetSize(cpBody *body)
{
	cpShape *shape = body->shapeList;
	if(!shape) return cpv(0.0f, 0.0f);
	if(shape->klass->type == CP_CIRCLE_SHAPE){
		float r = ((cpCircleShape *)shape)->r;
		return cpv(r + r, r + r);
	}
	struct cpSplittingPlane *planes = ((cpPolyShape *)shape)->planes;
	return cpv(planes[0].v0.x - planes[3].v0.x, planes[0].v0.y - planes[1].v0.y);
}

// ---------------------------------------------------------------------------------------
// Body state

// Sets the angle and updates the shapes' boxes in the index.
// Quirk: the reindex goes to the LAST space made by Space_Create, not the body's space.
EXPORT void Body_SetAngle(cpBody *body, float angle)
{
	cpBodySetAngle(body, angle);
	cpSpaceReindexShapesForBody(g_space, body);
}

// The body's angle in radians.
EXPORT float Body_GetAngle(cpBody *body)
{
	return body->a;
}

// Moves the body (wakes it; no reindex, so a static body keeps its old index box).
EXPORT void Body_SetPosition(cpBody *body, float x, float y)
{
	cpBodySetPosition(body, cpv(x, y));
}

// The body's position.
EXPORT cpVect Body_GetPosition(cpBody *body)
{
	return body->p;
}

// Sets the velocity (wakes the body).
EXPORT void Body_SetVelocity(cpBody *body, float x, float y)
{
	cpBodySetVelocity(body, cpv(x, y));
}

// The body's velocity.
EXPORT cpVect Body_GetVelocity(cpBody *body)
{
	return body->v;
}

// Sets the collision type of the head shape (1 = report collisions to the game).
// No check for a missing shape, like the original.
EXPORT void Body_SetCollisionCallbackType(cpBody *body, uint32_t type)
{
	body->shapeList->type = (cpCollisionType)type;
}

// Sets the mass (the moment stays). Aborts the process for static or kinematic bodies.
EXPORT void Body_SetMass(cpBody *body, float mass)
{
	cpBodySetMass(body, mass);
}

// The body's mass.
EXPORT float Body_GetMass(cpBody *body)
{
	return body->m;
}

// Sets the force for the next step (wakes the body; the step resets it to zero).
EXPORT void Body_SetForce(cpBody *body, float x, float y)
{
	cpBodySetForce(body, cpv(x, y));
}

// The body's current force.
EXPORT cpVect Body_GetForce(cpBody *body)
{
	return body->f;
}

// Applies an impulse at a world point.
EXPORT void Body_ApplyImpulseAtWorldPoint(cpBody *body, float ix, float iy, float wx, float wy)
{
	cpBodyApplyImpulseAtWorldPoint(body, cpv(ix, iy), cpv(wx, wy));
}

// Adds a force (and its torque) at a world point.
EXPORT void Body_ApplyForceAtWorldPoint(cpBody *body, float fx, float fy, float wx, float wy)
{
	cpBodyApplyForceAtWorldPoint(body, cpv(fx, fy), cpv(wx, wy));
}

// Sets the type from the game's DXBodyType: 1 static, 2 dynamic, 3 kinematic,
// 4 dynamic + sensor. Any call first clears the head shape's sensor flag.
EXPORT void Body_SetType(cpBody *body, uint8_t dxType)
{
	if(body->shapeList) body->shapeList->sensor = cpFalse;
	switch(dxType){
		case 1: cpBodySetType(body, CP_BODY_TYPE_STATIC); break;
		case 2: cpBodySetType(body, CP_BODY_TYPE_DYNAMIC); break;
		case 3: cpBodySetType(body, CP_BODY_TYPE_KINEMATIC); break;
		case 4:
			cpBodySetType(body, CP_BODY_TYPE_DYNAMIC);
			if(body->shapeList) body->shapeList->sensor = cpTrue;
			break;
		default: break;
	}
}

// The body's DXBodyType: 4 if the head shape is a sensor, else 1 static, 3 kinematic,
// 2 dynamic. Crashes on a body without shapes, like the original.
EXPORT uint8_t Body_GetType(cpBody *body)
{
	if(body->shapeList->sensor == 1) return 4;
	if(body->sleeping.idleTime == INFINITY) return 1;
	return body->m == INFINITY ? 3 : 2;
}

// The body's userData.
EXPORT void *Body_GetUserData(cpBody *body)
{
	return body->userData;
}

// Sets the userData of the body and of its head shape.
EXPORT void Body_SetUserData(cpBody *body, void *data)
{
	body->userData = data;
	if(body->shapeList) body->shapeList->userData = data;
}

// Category bits of the head shape (no check for a missing shape).
EXPORT uint32_t Body_GetCategoryMask(cpBody *body)
{
	return body->shapeList->filter.categories;
}

// Collision mask of the head shape (no check for a missing shape).
EXPORT uint32_t Body_GetCollisionMask(cpBody *body)
{
	return body->shapeList->filter.mask;
}

// Sets the head shape's collision mask.
EXPORT void Body_SetCollisionMask(cpBody *body, uint32_t mask)
{
	if(body->shapeList) body->shapeList->filter.mask = mask;
}

// Sets the head shape's category bits.
EXPORT void Body_SetCategoryMask(cpBody *body, uint32_t mask)
{
	if(body->shapeList) body->shapeList->filter.categories = mask;
}

// Quirk: returns TRUE when the two head shapes do NOT touch (filters ignored).
EXPORT int Body_Collides(cpBody *body1, cpBody *body2)
{
	cpContactPointSet set = cpShapesCollide(body1->shapeList, body2->shapeList);
	return set.count == 0;
}
