#nullable enable

using Apotheosis.Content.Sigils.Rings;
using Apotheosis.Runtime.Sigils.Hosting;
using Apotheosis.Runtime.Sigils.Topology;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace Apotheosis.Content.Items.Weapons
{
    /// <summary>内置双环制式法阵的远程步枪，通过抽取回蓝为弹幕充能相位折跃。</summary>
    public sealed class SurveyDefenseRifleMK12 : ModItem, IBuiltInSigilItem
    {
        public override string Texture => $"Terraria/Images/Item_{ItemID.Musket}";

        public override void SetDefaults()
        {
            Item.damage = 18;
            Item.DamageType = DamageClass.Ranged;
            Item.useTime = 22;
            Item.useAnimation = 22;
            Item.useStyle = ItemUseStyleID.Shoot;
            Item.noMelee = true;
            Item.knockBack = 2.5f;
            Item.crit = 4;
            Item.shoot = ProjectileID.PurificationPowder;
            Item.shootSpeed = 12f;
            Item.useAmmo = AmmoID.Bullet;
            Item.UseSound = VanillaAssets.Sounds.Ranged.Gun;
            Item.autoReuse = false;
            Item.rare = ItemRarityID.Blue;
            Item.value = Item.buyPrice(silver: 50);
        }

        /// <summary>装配中心空槽与外环三节点，并建立默认非锁定连线。</summary>
        public void ConfigureBuiltInSigil(Sigil sigil)
        {
            CoreSingleSlotRing coreRing = new();
            SurveyorRifleOuterRing outerRing = new();
            outerRing.PopulateDefaultNodes();

            sigil.TryAddRing(coreRing);
            sigil.TryAddRing(outerRing);

            SlotAddress drainSlot = new(SigilRingLevelId.OuterRingLevel, 0);
            SlotAddress warpSlot = new(SigilRingLevelId.OuterRingLevel, 1);
            SlotAddress enhanceSlot = new(SigilRingLevelId.OuterRingLevel, 2);
            sigil.TryConnect(drainSlot, warpSlot, isLocked: false);
            sigil.TryConnect(warpSlot, enhanceSlot, isLocked: false);
        }

        public override void AddRecipes()
        {
            CreateRecipe()
                .AddRecipeGroup(RecipeGroups.IronBar, 12)
                .AddIngredient(ItemID.Obsidian, 8)
                .AddTile(TileID.Anvils)
                .Register();
        }
    }
}
